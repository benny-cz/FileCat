using System.ComponentModel;
using FileCat.Core.Archives;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Archives;

internal sealed partial class WindowsArchiveFile
{
    public WindowsArchiveOuterMetadata CaptureOuterMetadata(CancellationToken cancellationToken = default)
    {
        lock (parent.Gate)
        {
            EnsureLive(); cancellationToken.ThrowIfCancellationRequested();
            if (writable) throw Fault.New<InvalidOperationException>(ArchivesMsg.SealOwnedArtifactBeforeCapturingItsText);
            try
            {
                WindowsArchiveOuterMetadata Capture()
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    uint links = Validate();
                    var basic = NtFile.GetBasic(handle);
                    byte[] security = WindowsArchiveNative.ReadOuterSecurity(handle);
                    var origin = ReadOrigin(cancellationToken);
                    if (origin.State == ArchiveOriginState.Unavailable)
                        throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, ArchivesMsg.ArchiveOriginMarkCouldNotCaptured), ArchivesMsg.ArchiveOriginMarkCouldNotCapturedText);
                    return new(Identity, basic, links, security, origin);
                }
                // An observed change during capture is refused. Two matching observations do not establish atomicity
                // against equivalent-privilege ABA races; retirement/publication must acquire fresh observations.
                var first = Capture(); var second = Capture();
                if (first.Digest != second.Digest)
                    throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.SourceChanged, ArchivesMsg.ArchiveOuterMetadataChangedWhileBeing), ArchivesMsg.ArchiveOuterMetadataChangedWhileBeingText);
                return second;
            }
            catch (ArchiveWriteException) { throw; }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable,
                    ArchivesMsg.ArchiveOuterPermissionsLabelMetadataCould), ArchivesMsg.ArchiveOuterPermissionsLabelMetadataCouldText);
            }
        }
    }
}
