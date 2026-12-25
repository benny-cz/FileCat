using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Remote.Messages;

namespace FileCat.Remote.Sftp;

/// <summary>Retains the original inspected server path until the draft is canceled or transferred to a job.</summary>
internal sealed class SftpPermissionEdit(SftpPermissionPathReview review, PermissionSubject subject, ItemRef source, string device)
    : IDisposable
{
    private SftpPermissionPathReview? _review = review;
    private SftpPermissionPathReview Active => _review ?? throw Fault.New<InvalidOperationException>(SftpMsg.OpenFreshPermissionsReviewText);

    internal uint PairedUser(uint user) => Active.UnchangedUser(user);
    internal bool ModeWritesRefused => Active.ModeWritesRefused;
    internal SftpPermissionPlan Preview(PermissionDraft draft) => SftpPermissionMutation.Preview(Active, subject.Authority, draft);

    internal ReviewedPermissionOperation Prepare(PermissionDraft draft, SftpPermissionPlan accepted, bool acceptSetId, CancellationToken cancellation)
    {
        var owned = Interlocked.Exchange(ref _review, null) ?? throw Fault.New<InvalidOperationException>(SftpMsg.OpenFreshPermissionsReviewText);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            owned.Revalidate(cancellation);
            var plan = SftpPermissionMutation.Preview(owned, subject.Authority, draft);
            if (plan.NeedsSetIdConsent != accepted.NeedsSetIdConsent || !plan.Stages.SequenceEqual(accepted.Stages))
                throw Fault.New<SftpPermissionPathConflictException>(SftpMsg.ExpectedChangesDifferText);
            if (!acceptSetId && plan.NeedsSetIdConsent)
                throw Fault.New<RefusedOperationException>(SftpMsg.AcceptSetIdEffectsText);
            return SftpPermissionMutation.Prepare(owned, subject, source, plan, device);
        }
        catch { owned.Dispose(); throw; }
    }

    public void Dispose() => Interlocked.Exchange(ref _review, null)?.Dispose();
}
