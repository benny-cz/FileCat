using FileCat.Core.Jobs;

namespace FileCat.Core.Permissions;

/// <summary>One bound local mode change, from inspection through the reviewed permissions job.</summary>
public interface IUnixModeChangeReview : IDisposable
{
    PermissionSnapshot Snapshot { get; }
    string? Refusal { get; }
    ushort? CurrentMode { get; }
    ushort? ExpectedMode { get; }
    bool IsPrepared { get; }
    string NativeCall { get; }
    string BindingNotice { get; }
    ushort Prepare(ushort bits, CancellationToken cancellation);
    Job Submit(JobManager jobs, Action<Job>? register = null);
}
