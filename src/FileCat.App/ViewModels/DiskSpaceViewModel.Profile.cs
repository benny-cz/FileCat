using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

public sealed partial class DiskSpaceViewModel
{
    public LocalizedText? ContinuityNotice { get; private set; }

    private void SetContinuityNotice(AnalysisHostProfileIdentity? identity)
    {
        ContinuityNotice = identity is null
            ? DiskUsageMsg.PrivateProfileContinuityCouldNotLoadedText
            : identity.HasHostContext ? null
            : DiskUsageMsg.HostContextUnavailableComparisonCanUseText;
    }
}
