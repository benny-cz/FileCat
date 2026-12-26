using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Localization;
using Microsoft.Win32.SafeHandles;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Platform.Windows.Messages;

namespace FileCat.Platform.Windows.Mtp;

/// <summary>Retire only the bytes uploaded to the device, using the held file handle for deletion.</summary>
internal static class MtpMoveSafety
{
    /// <summary>A private name beside the source, which a Move holds it under while it retires it.</summary>
    [return: Technical]
    internal static string HoldName(string source) => source + ".filecat-move-" + Guid.NewGuid().ToString("N") + ".hold";

    /// <summary>
    /// Retires a moved file's local source through a hold name journaled durably first, as an SFTP Move does (review
    /// findings R-H1 and R-M11): after a crash, interrupted-job review puts the original back under its name, or keeps it
    /// and says where; it never offers to delete it. <paramref name="retireVia"/> retires it through the hold name it is
    /// given and says whether it did.
    /// </summary>
    internal static bool RetireJournaled(JobJournal journal, string source, Func<string, bool> retireVia)
    {
        string held = HoldName(source);
        int step = journal.RenameVia(source, source, held);
        journal.Flush();
        bool retired = false;
        try { retired = retireVia(held); }
        finally
        {
            if (retired) journal.Done(step, StepOutcome.Committed);
            else if (File.Exists(held))
            {
                // The step stays open, so that interrupted-job review finds the held original and restores it.
                journal.RequireRecovery();
                journal.Note($"The moved file's local source is retained at {held}.");
            }
            else journal.Done(step, StepOutcome.PartiallyApplied);
        }
        return retired;
    }

    /// <param name="held">The hold name (<see cref="HoldName"/>), journaled before this is called.</param>
    /// <param name="uploadedIdentity">The source's identity when it was uploaded; null where the volume has none.</param>
    /// <param name="identitySurvivesRename">False on FAT and exFAT, where the longer hold name can move the file's
    /// directory entry and with it its identity (review finding R-M2): there the held bytes alone decide.</param>
    internal static void RetireVerifiedSource(string source, string held, byte[] uploadedDigest, FileIdentity? uploadedIdentity,
        bool identitySurvivesRename = true)
    {
        File.Move(source, held);
        bool retired = false;
        try
        {
            if ((File.GetAttributes(held) & FileAttributes.ReparsePoint) != 0)
                throw Fault.New<IOException>(MtpMsg.SourceBecameLinkText);

            // Read and mark the same held object for deletion. A concurrent pathname replacement cannot
            // redirect SetFileInformationByHandle to another object.
            using var handle = CreateFileW(held, 0x8001_0000 /* GENERIC_READ | DELETE */,
                0x0000_0001 /* FILE_SHARE_READ */, 0, 3 /* OPEN_EXISTING */,
                0x0200_0000 /* FILE_FLAG_OPEN_REPARSE_POINT */, 0);
            if (handle.IsInvalid) throw Fault.New<IOException>(MtpMsg.SourceNotHeldText, new Win32Exception(Marshal.GetLastWin32Error()));
            if (identitySurvivesRename)
            {
                if (uploadedIdentity is not { } expected) throw Fault.New<IOException>(MtpMsg.UploadedSourceHasNoIdentityText);
                FileIdentity current;
                try { current = ProtectedHexFile.Identity(handle); }
                catch (Win32Exception ex) { throw Fault.New<IOException>(MtpMsg.HeldSourceIdentityUnreadableText, ex); }
                if (current != expected)
                    throw Fault.New<IOException>(MtpMsg.SourceObjectChangedText);
            }
            using var input = new FileStream(handle, FileAccess.Read, 1024 * 1024);
            byte[] heldDigest = SHA256.HashData(input);
            if (!CryptographicOperations.FixedTimeEquals(uploadedDigest, heldDigest))
                throw Fault.New<IOException>(MtpMsg.SourcePathChangedText);
            var disposition = new FileDispositionInfo { DeleteFile = 1 };
            if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref disposition, Marshal.SizeOf<FileDispositionInfo>()))
                throw Fault.New<IOException>(MtpMsg.SourceNotRetiredText, new Win32Exception(Marshal.GetLastWin32Error()));
            retired = true;
        }
        finally
        {
            if (!retired && File.Exists(held))
            {
                if (File.Exists(source))
                    throw Fault.New<IOException>(MtpMsg.HeldSourceRemainsNameTakenText(PathValue.Local(held)));
                try { File.Move(held, source); }
                catch (IOException ex)
                {
                    throw Fault.New<IOException>(MtpMsg.HeldSourceRemainsText(PathValue.Local(held)), ex);
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo { public int DeleteFile; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        ref FileDispositionInfo information, int size);
}
