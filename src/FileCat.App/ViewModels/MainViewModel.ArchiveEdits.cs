using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;
using SessionCommit = FileCat.Edits.EditCommitCustody<FileCat.Core.Jobs.Job, FileCat.Core.Edit.EditCommitCopy, FileCat.Core.Archives.ArchiveJobPassword>.Pending;

namespace FileCat.App.ViewModels;

public sealed partial class MainViewModel
{
    private sealed class NativeEditSource(MainViewModel owner, ArchiveTargetReview target, IArchiveRetainedFile held,
        string rawPath, ArchiveJobPassword? password) : IArchiveEditSource
    {
        public ArchiveTargetReview Target { get; } = target;
        public ArchiveManifestMember Member { get; } = ArchiveEditEvidence.UniqueMember(target, rawPath);
        public IContentSource OpenContent(CancellationToken ct) => Target.Profile.Format == ArchiveWriteFormat.Zip
            ? owner.Services.Zip.OpenReviewedMember(Target, Member.Name, ct)
            : owner.Services.Archives.OpenReviewedMember(Target, Member.Name, password, ct);
        public void ReviewSource(CancellationToken ct)
        {
            owner.CheckSessionAction(); held.Review(Target.Native, ct); owner.CheckSessionAction();
        }
        public string WorkingIdentity(SafeFileHandle handle) => owner.Services.Archives.GetOpenedSourceIdentity(handle) ??
            throw Fault.New<IOException>(ArchiveEditsMsg.NoStableIdentityText);
        public void PreserveOrigin(FileStream working,EditDirectoryLease? files,string workingPath,CancellationToken ct)
        {
            // Native storage: through the folder FileCat holds (its own review, no path). The legacy folder: by its path.
            if (files is not null) files.CopyOrigin(working,Path.GetFileName(workingPath),Target.Native.Origin,ct);
            else if (OperatingSystem.IsWindows()) FileCat.Platform.Windows.Archives.WindowsArchiveEditOrigin.Copy(working,workingPath,Target.Native.Origin,ct);
            else ArchiveUnixOrigin.CopyToNewWorkingFile(working.SafeFileHandle, Target.Native.Origin, ct);
        }
    }

    private sealed record NativeEditSelection(string RawPath);

    private async Task EditNativeArchiveMemberAsync(ItemRef item)
    {
        // An edit of this member started on the old ZIP route (before a ZIP route was composed) is still that edit: show or
        // reopen it, never start a second, conflicting one (review finding of 12 November 2026; release text, Downgrade).
        if (item.Parent.Scheme == Schemes.Zip && await ReopenLegacyZipEditAsync(item)) return;
        // Plan §11.6: a duplicate name is explained up front, before any review or password, with extraction offered.
        if (HasDuplicateName(item))
        {
            var answer = await Dialogs.ShowCustomAsync(ArchiveEditsMsg.EditMemberTitle, new Avalonia.Controls.TextBlock
            {
                Text = ArchiveEditsMsg.SeveralWithThisName,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 560,
            }, [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true, IsDefault: true), new DialogButton(ArchiveEditsMsg.ExtractThisCopy, "extract")]);
            if (answer as string == "extract") await TransferAsync(JobKind.Copy, [item]);
            return;
        }
        try { await PrepareNativeArchiveEditAsync(item); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { if (EditSessionsActive) Notify(ArchiveEditsMsg.CannotEditMemberText(ErrorText.ForPeople(error)), true); }
    }

    /// <summary>Shows or reopens an old-route ZIP edit of this member; false when there is none. Never creates one.</summary>
    private async Task<bool> ReopenLegacyZipEditAsync(ItemRef item)
    {
        if (item.Parent.Container is not { IsFileSystem: true }) return false;
        string archive = ArchiveFile(item.Parent), member = MemberPath(item);
        EditSessionRecord? existing;
        try { existing = await MutationIoAsync(archive, () => Services.EditSessions.Find(archive, member), CheckSessionAction); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        if (existing is null) return false;
        await PrepareEditSessionAsync(item, "zip:" + archive + "/" + member, () => Services.EditSessions.Find(archive, member),
            (_, _) => throw Fault.New<IOException>(ArchiveEditsMsg.EarlierEditClosedText()),
            ArchiveEditsMsg.OpeningEarlierEditText(item.Name));
        return true;
    }

    private bool HasDuplicateName(ItemRef item)
    {
        if (item.Ordinal > 0) return true;
        if (ActiveTab?.Listing is not { } listing) return false;
        int same = 0;
        for (int i = 0; i < listing.VisibleCount; i++)
        {
            var entry = listing.GetVisible(i);
            if (entry.Kind == item.Kind && string.Equals(entry.Name, item.Name, StringComparison.Ordinal) && ++same > 1) return true;
        }
        return false;
    }

    private async Task PrepareNativeArchiveEditAsync(ItemRef item)
    {
        if (ActiveTab is not { } tab || item.ArchiveRevision is not { } revision)
        { Notify(item.ArchiveMutationProblem ?? ArchiveEditsMsg.RefreshBeforeEditingText, true); return; }
        using var scope = new PreparationScope(tab, Services.Io);
        using var command = await PrepareNativeArchiveCommandAsync(item.Parent, expectedRevision: revision);
        if (command is null || !scope.Current) return;
        var selected = await RunArchivePreparationAsync(command.Target.Path, ArchiveEditsMsg.PrepareEditTitle, ArchiveEditsMsg.CheckingMember, ct =>
        {
            scope.Check();
            string raw = item.Parent.Scheme == Schemes.Zip ? Services.Zip.ReviewedMemberPath(command.Target, item, ct)
                : Services.Archives.ReviewedMemberPath(command.Target, item, command.Password, ct);
            _ = ArchiveEditEvidence.UniqueMember(command.Target, raw); scope.Check(); return new NativeEditSelection(raw);
        });
        if (selected is null || !scope.Current) return;
        await PrepareEditSessionAsync(item, "native:" + command.Target.Native.Version.Identity + "/" + selected.RawPath,
            () => Services.EditSessions.FindArchive(command.Target.Path, command.Target.Profile.Format, command.Target.Native.Version.Identity, selected.RawPath),
            (_, ct) => Services.Jobs.ReadReviewedArchive(command.Target, held => Services.EditSessions.CreateArchive(
                new NativeEditSource(this, command.Target, held, selected.RawPath, command.Password), item.Name, ct), ct),
            ArchiveEditsMsg.ExtractingForArchiveEditText(item.Name),
            command.SignedCabinet ? ArchiveEditsMsg.SignatureLostWithEditText : null);
    }

    private async Task CommitNativeArchiveSessionAsync(EditSessionRecord session, TabViewModel? origin)
    {
        if (session.ArchiveProfile is null) throw Fault.New<NotSupportedException>(ArchiveEditsMsg.NoArchiveProfileText);
        var location = session.ArchiveFormat == ArchiveWriteFormat.Zip ? ZipProvider.ForFile(session.ArchivePath)
            : FileCat.Archives.ArchiveProvider.ForFile(session.ArchivePath, session.ArchiveFormat switch
        {
            ArchiveWriteFormat.Tar => FileCat.Archives.ArchiveKind.Tar,
            ArchiveWriteFormat.TarGzip => FileCat.Archives.ArchiveKind.TarGzip,
            ArchiveWriteFormat.TarBzip2 => FileCat.Archives.ArchiveKind.TarBzip2,
            ArchiveWriteFormat.TarZstd => FileCat.Archives.ArchiveKind.TarZstd,
            ArchiveWriteFormat.Rar5 => FileCat.Archives.ArchiveKind.Rar,
            ArchiveWriteFormat.SevenZip => FileCat.Archives.ArchiveKind.SevenZip,
            ArchiveWriteFormat.Gzip => FileCat.Archives.ArchiveKind.Gzip,
            ArchiveWriteFormat.Bzip2 => FileCat.Archives.ArchiveKind.Bzip2,
            ArchiveWriteFormat.Zstd => FileCat.Archives.ArchiveKind.Zstd,
            ArchiveWriteFormat.Cab => FileCat.Archives.ArchiveKind.Cab,
            _ => throw Fault.New<NotSupportedException>(ArchiveEditsMsg.ProfileUnavailableText),
        });
        using var command = await PrepareNativeArchiveCommandAsync(location, requestedProfile: session.ArchiveProfile);
        if (command is null)
        {
            CheckSessionAction();
            // Plan §12.2: an archive that is missing, moved, unsupported or no longer writable keeps the working copy and the
            // session, and offers Save copy and a fresh, manually chosen workflow (the working copy, ready to copy anywhere).
            var answer = await Dialogs.ShowCustomAsync(ArchiveEditsMsg.EditKeptTitle, new Avalonia.Controls.TextBlock
            {
                Text = ArchiveEditsMsg.ArchiveNotPrepared(Path.GetFileName(session.ArchivePath)),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 640,
            }, [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(ArchiveEditsMsg.ShowWorkingCopy, "show"), new(EditSessionsMsg.SaveMyCopy, "copy", IsDefault: true)]);
            if (answer as string == "copy") await SaveSessionCopyAsync(session);
            else if (answer as string == "show") ShowSessionWorkingCopy(session);
            return;
        }
        var check = EditSessionStore.ReviewArchive(session, command.Target);
        if (check == CommitCheck.MemberChanged)
        {
            var answer = await Dialogs.ShowCustomAsync(ArchiveEditsMsg.EditConflictTitle, new Avalonia.Controls.TextBlock
            {
                Text = ArchiveEditsMsg.MemberNoLongerSame(new PathValue(session.MemberDisplay, PathSyntax.Slash)),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 640,
            }, [new(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new(EditSessionsMsg.SaveMyCopy, "copy", IsDefault: true)]);
            if (answer as string == "copy") await SaveSessionCopyAsync(session);
            return;
        }
        bool rebase = check == CommitCheck.ArchiveChanged;
        if (rebase && !await Dialogs.ConfirmAsync(EditSessionsMsg.ArchiveChangedTitle,
            ArchiveEditsMsg.ApplyToCurrentQuestion(new PathValue(session.MemberDisplay, PathSyntax.Slash)), ArchiveEditsMsg.ApplyToCurrent)) return;
        if (command.SignedCabinet && await ReadEditStateAsync(session, CheckSessionAction) == EditState.Modified &&
            !await Dialogs.ConfirmAsync(ArchiveEditsMsg.CommitIntoSignedTitle, ArchiveMemberCommandsMsg.SignedCabinetChange, EditSessionsMsg.Commit)) return;
        CheckSessionAction();
        using var owner = Services.Jobs.BeginDirectMutation();
        var copy = await PrepareEditCommitAsync(session);
        ArchiveJobPassword? readback = null; Job? admitted = null;
        try
        {
            var plan = EditSessionStore.CommitArchivePlan(session, command.Target, copy, rebase);
            if (command.Password is { } password)
            { using var grant = password.CreateGrant(); readback = grant.UseOnce(value => new ArchiveJobPassword(value)); }
            _ = Operations; CheckSessionAction();
            var job = Services.Jobs.SubmitArchive(plan, command.TakePassword(), description: EditSessionsMsg.CommitMemberText(session.DisplayName, session.DisplayTarget),
                register: value =>
                {
                    admitted = value; _sessionCommits.Register(value, session, copy, readback);
                }, isEditSessionCommit: true);
            readback = null;
            if (origin is not null) Track(job, origin);
        }
        catch
        {
            if (admitted is not null) _sessionCommits.AbandonRegistration(admitted);
            readback?.Dispose(); copy.Dispose(); throw;
        }
    }

    /// <summary>Selects the session's working copy in the active panel; the session itself is unchanged.</summary>
    internal void ShowSessionWorkingCopy(EditSessionRecord session)
    {
        if (ActiveTab is not { } tab || Path.GetDirectoryName(session.WorkingPath) is not { } folder) return;
        tab.Navigate(Location.FileSystem(folder), Path.GetFileName(session.WorkingPath));
        Notify(ArchiveEditsMsg.WorkingCopySelectedText());
    }

    private async Task AcknowledgeNativeArchiveEditAsync(Job job, SessionCommit commit)
    {
        var published = job.ArchiveEditPublication ?? throw Fault.New<IOException>(ArchiveEditsMsg.NoPublicationReceiptText);
        // Plan §12.2 "Commit completed": read back what was actually published before the baseline moves.
        var reviewed = await ReviewArchiveTargetAsync(published.Path, published.Profile, commit.ReadbackPassword, title: ArchiveEditsMsg.CheckSavedTitleText,
            message: ArchiveEditsMsg.ReadingSavedArchiveText);
        CheckSessionAction();
        if (reviewed is null) throw new OperationCanceledException();
        var acknowledged = await RunArchivePreparationAsync(published.Path, ArchiveEditsMsg.ConfirmEditTitle, ArchiveEditsMsg.ReadingPublishedMember, ct =>
        {
            CheckSessionAction();
            using var owner = Services.Jobs.BeginDirectMutation();
            return Services.Jobs.ReadReviewedArchive(reviewed, held => Services.EditSessions.CommittedArchive(
                commit.Session, new NativeEditSource(this, reviewed, held, commit.Session.MemberPath, commit.ReadbackPassword), commit.Copy, published, ct), ct);
        });
        if (acknowledged is null) throw new OperationCanceledException();
    }
}
