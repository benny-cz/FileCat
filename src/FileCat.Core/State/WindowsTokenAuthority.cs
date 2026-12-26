using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FileCat.Core.State;

/// <summary>Refuse persistence through same-account writable paths when Windows gives this process a high token.</summary>
public static partial class WindowsTokenAuthority
{
    private const nint EffectiveToken = -6; // GetCurrentThreadEffectiveToken: the thread's own token, or else the process's
    private const int TokenElevationType = 18, TokenIntegrityLevel = 25;
    private const int LongestLabel = 256;
    private const uint HighLevel = 0x3000;

    public static unsafe bool HasDefaultElevationType
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                int type = 0;
                return GetTokenInformation(identity.Token, TokenElevationType, &type, sizeof(int), out _) && type == 1;
            }
            catch (SystemException) { return false; }
        }
    }

    /// <summary>
    /// The integrity level is high or above it. Also true when Windows does not say, so that every refusal stands.
    /// </summary>
    /// <remarks>
    /// Every start of FileCat asks this before anything else, so it reads the token itself: to load .NET's library of
    /// identities for one number takes 10 ms.
    /// </remarks>
    public static unsafe bool IsHighIntegrity
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            byte* label = stackalloc byte[LongestLabel];
            if (!GetTokenInformation(EffectiveToken, TokenIntegrityLevel, label, LongestLabel, out _)) return true;
            // The label begins with the address of its SID, S-1-16-<level>. The level follows the bytes that all of them share.
            byte* sid = *(byte**)label;
            return !new ReadOnlySpan<byte>(sid, MandatoryLabel.Length).SequenceEqual(MandatoryLabel)
                || *(uint*)(sid + MandatoryLabel.Length) >= HighLevel;
        }
    }

    // Revision 1, one number after the authority, and the authority 16 in six bytes.
    private static ReadOnlySpan<byte> MandatoryLabel => [1, 1, 0, 0, 0, 0, 0, 16];

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(nint token, int informationClass, void* buffer, int length, out int needed);
}
