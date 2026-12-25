using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Edit;

internal static class EditSaveCopyNames
{
    // A user-selected destination follows the native filesystem's name limits, not extraction portability rules.
    internal static void Validate(string value)
    {
        if(PathUtil.ValidateNewName(value) is { } problem)throw Fault.Attach(new ArgumentException(problem.ToString(),nameof(value)),problem);
        if(value.Any(c=>c<32||c==127||c is '/' or '\\'))throw Fault.Attach(new ArgumentException(EditMsg.SingleUnambiguousSavedCopyFilenameRequired,nameof(value)), EditMsg.SingleUnambiguousSavedCopyFilenameRequiredText);
        try
        {
            int bytes=ArchiveWritePolicy.Utf8.GetByteCount(value);
            if(!OperatingSystem.IsWindows()&&bytes>255)throw Fault.Attach(new ArgumentException(EditMsg.SavedCopyFilenameExceedsUnixByte,nameof(value)), EditMsg.SavedCopyFilenameExceedsUnixByteText);
        }
        catch(EncoderFallbackException error){throw Fault.Attach(new ArgumentException(EditMsg.SavedCopyFilenameHasInvalidUnicode,nameof(value),error), EditMsg.SavedCopyFilenameHasInvalidUnicodeText);}
    }
}
