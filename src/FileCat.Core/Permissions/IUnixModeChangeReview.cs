using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Core.Permissions;

/// <summary>One bound local mode change, from inspection through the reviewed permissions job.</summary>
public interface IUnixModeChangeReview : IDisposable
{
    PermissionSnapshot Snapshot { get; }
    LocalizedText? Refusal { get; }
    ushort? CurrentMode { get; }
    ushort? ExpectedMode { get; }
    bool IsPrepared { get; }
    LocalizedText NativeCall { get; }
    LocalizedText BindingNotice { get; }

    /// <summary>The change names the object by its parent folder and name, so a replacement of the name can make the outcome uncertain.</summary>
    bool NamesParentAndEntry { get; }

    ushort Prepare(ushort bits, CancellationToken cancellation);
    Job Submit(JobManager jobs, Action<Job>? register = null);
}
