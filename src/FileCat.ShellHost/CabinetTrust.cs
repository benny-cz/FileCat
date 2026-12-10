using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.Inspect;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;

namespace FileCat.ShellHost;

/// <summary>One native, offline cabinet verification in a separate, short-lived low-integrity helper.</summary>
internal static unsafe partial class CabinetTrust
{
    internal static readonly Guid CabinetSubject = new("C689AABA-8E78-11D0-8C47-00C04FC295EE");
    private static readonly Guid GenericVerify = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

    internal static int Serve()
    {
        if (!OperatingSystem.IsWindows()) return 2;
        Mitigations.Apply();
        using var input = new BinaryReader(Console.OpenStandardInput());
        using var output = new BinaryWriter(Console.OpenStandardOutput());
        ShellHostProtocol.WriteStatus(output, ShellHostProtocol.Status.Text, ShellHostProtocol.ReadyMessage);
        if (!ShellHostProtocol.TryReadRequest(input, out byte kind, out int size, out string path) ||
            kind != ShellHostProtocol.TrustRequest || size != 1 || string.IsNullOrWhiteSpace(path)) return 3;
        try
        {
            ShellHostProtocol.WriteStatus(output, ShellHostProtocol.Status.Text, Check(path));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or
            ArgumentException or DllNotFoundException or EntryPointNotFoundException)
        {
            // A failed native call produces no success frame. The parent reports Unavailable.
            return 4;
        }
    }

    internal static string Check(string path) => Check(path, NativeChainCall, NativeTrustCall);

    /// <summary>The check of <see cref="Check(string)"/> with the guard's chain builds and Windows' verification
    /// calls given (CABS SF-01: tests see that the guard comes before each call of Windows).</summary>
    internal static string Check(string path, ChainCall chain, TrustCall trust)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) throw new IOException("Trust needs a full path.");
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        byte* identity = stackalloc byte[24];
        if (!GetFileInformationByHandleEx(file, 18 /* FileIdInfo */, identity, 24))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        ulong volume = BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(identity, 8));
        UInt128 fileId = BinaryPrimitives.ReadUInt128LittleEndian(new ReadOnlySpan<byte>(identity + 8, 16));
        Guid subject;
        fixed (char* name = path)
            if (!CryptSIPRetrieveSubjectGuid(name, file, &subject))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (subject != CabinetSubject)
            return SignatureTrustAnswer.Format(new SignatureTrustAnswer(true, 0, null, volume, fileId));

        // The root guard keeps Windows from adding a root to the computer's store during the check (CABS Q-3).
        int embedded = GuardedEmbedded(path, file, subject, chain) ?? VerifyFile(path, file, subject, trust);
        int? catalog = VerifyCatalogs(path, file, chain, trust);
        return SignatureTrustAnswer.Format(new SignatureTrustAnswer(false, embedded, catalog, volume, fileId));
    }

    internal static int VerifyFile(string path, SafeFileHandle file, Guid subject, TrustCall trust)
    {
        fixed (char* name = path)
        {
            var info = FileInfo(name, file, &subject);
            return Verify(1, &info, trust);
        }
    }

    internal static WintrustFileInfo FileInfo(char* path, SafeFileHandle file, Guid* subject) => new()
    {
        Size = (uint)sizeof(WintrustFileInfo), Path = path,
        File = file.DangerousGetHandle(), KnownSubject = subject,
    };

    /// <summary>The hash algorithms of the catalog search, in the order Windows' catalogs are asked (helper step 4).</summary>
    internal static readonly string[] CatalogAlgorithms = ["SHA256", "SHA1"];

    internal static int? VerifyCatalogs(string path, SafeFileHandle file, ChainCall chain, TrustCall trust) =>
        SearchCatalogs(algorithm => CatalogVerifications(algorithm, path, file, chain, trust));

    /// <summary>
    /// The decision of the catalog search (EMBEDDED_AND_SIGNATURES §3.3, helper step 4): every catalog that holds the
    /// file's hash, by SHA-256 membership first and then by SHA-1, is verified in turn; the first that Windows accepts
    /// ends the search with 0, otherwise the first refusal is the result, and null means that no catalog holds the file.
    /// <paramref name="verifications"/> gives each algorithm's results lazily: a search that ends early disposes its
    /// enumeration, which releases what it holds.
    /// </summary>
    internal static int? SearchCatalogs(Func<string, IEnumerable<int>> verifications)
    {
        int? firstFailure = null;
        foreach (string algorithm in CatalogAlgorithms)
            foreach (int result in verifications(algorithm))
            {
                if (result == 0) return 0;
                firstFailure ??= result;
            }
        return firstFailure;
    }

    /// <summary>Windows' verification of each catalog that holds the file's hash under <paramref name="algorithm"/>.</summary>
    private static IEnumerable<int> CatalogVerifications(string algorithm, string path, SafeFileHandle file, ChainCall chain,
        TrustCall trust)
    {
        nint admin = 0;
        if (!AcquireCatalogAdmin(algorithm, out admin)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        nint current = 0;
        byte[] hash = new byte[64];
        try
        {
            uint size = CatalogHash(admin, file, hash);
            string tag = Convert.ToHexString(hash.AsSpan(0, (int)size));
            while (true)
            {
                // Windows consumes the previous enumeration context on advance; the final held one is released below.
                current = NextCatalog(admin, hash, size, current);
                if (current == 0 && CatalogSearchEnded(Marshal.GetLastPInvokeError())) yield break;
                yield return VerifyCatalog(current, admin, path, file, tag, hash, size, chain, trust);
            }
        }
        finally
        {
            if (current != 0) CryptCATAdminReleaseCatalogContext(admin, current, 0);
            CryptCATAdminReleaseContext(admin, 0);
        }
    }

    private static bool AcquireCatalogAdmin(string algorithm, out nint admin)
    {
        fixed (char* algorithmName = algorithm) return CryptCATAdminAcquireContext2(out admin, null, algorithmName, null, 0);
    }

    private static uint CatalogHash(nint admin, SafeFileHandle file, byte[] hash)
    {
        uint size = 0;
        if (!CryptCATAdminCalcHashFromFileHandle2(admin, file, &size, null, 0) || size is 0 or > 64)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        fixed (byte* bytes = hash)
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, file, &size, bytes, 0) || size is 0 or > 64)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        return size;
    }

    private static nint NextCatalog(nint admin, byte[] hash, uint size, nint previous)
    {
        fixed (byte* bytes = hash) return CryptCATAdminEnumCatalogFromHash(admin, bytes, size, 0, &previous);
    }

    private static int VerifyCatalog(nint catalog, nint admin, string path, SafeFileHandle file, string tag, byte[] hash, uint size,
        ChainCall chain, TrustCall trust)
    {
        var info = new CatalogInfo { Size = (uint)sizeof(CatalogInfo) };
        if (!CryptCATCatalogInfoFromContext(catalog, &info, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        string catalogPath = new(info.Path);
        if (RootGuard(catalogPath, chain) is int verdict) return verdict;
        fixed (char* catalogName = catalogPath)
        fixed (char* memberName = path)
        fixed (char* memberTag = tag)
        fixed (byte* bytes = hash)
        {
            var member = CatalogMember(catalogName, memberTag, memberName, file, bytes, size, admin);
            return Verify(2, &member, trust);
        }
    }

    /// <summary>The catalog member that the catalog call of <c>WinVerifyTrust</c> verifies: the file by handle and path,
    /// its hash and the hash's hexadecimal tag, the catalog's path and the catalog administrator context.</summary>
    internal static WintrustCatalogInfo CatalogMember(char* catalogPath, char* memberTag, char* memberPath, SafeFileHandle file,
        byte* hash, uint hashLength, nint admin) => new()
    {
        Size = (uint)sizeof(WintrustCatalogInfo),
        CatalogPath = catalogPath,
        MemberTag = memberTag,
        MemberPath = memberPath,
        MemberFile = file.DangerousGetHandle(),
        CalculatedHash = hash,
        HashLength = hashLength,
        Admin = admin,
    };

    /// <summary>One call of <c>WinVerifyTrust</c> with the generic verify action and the given data.</summary>
    internal delegate int TrustCall(Guid* action, WintrustData* data);

    internal static readonly TrustCall NativeTrustCall = static (action, data) => WinVerifyTrust(-1, action, data);

    /// <summary>
    /// Verifies <paramref name="subject"/> (choice 1: a file, 2: a catalog member) with the request's flags, then always
    /// closes the verification's state with the same data and <c>WTD_STATEACTION_CLOSE</c>, also when it failed.
    /// </summary>
    internal static int Verify(uint choice, void* subject, TrustCall call)
    {
        var action = GenericVerify;
        var data = TrustData(choice, subject);
        try { return call(&action, &data); }
        finally
        {
            data.StateAction = 2; // WTD_STATEACTION_CLOSE, even when verification returned an error.
            call(&action, &data);
        }
    }

    /// <summary>Windows ends a catalog search, with or without catalogs found before, with ERROR_NOT_FOUND (measured
    /// on the Windows test machine). Any other code is a failed search, not "no catalog": it aborts the request, so the
    /// parent shows "not checked" rather than a definite state (EMBEDDED_AND_SIGNATURES §3.3, helper step 4).</summary>
    internal static bool CatalogSearchEnded(int lastError) =>
        lastError == 1168 /* ERROR_NOT_FOUND */ ? true : throw new Win32Exception(lastError);

    internal static WintrustData TrustData(uint choice, void* subject) => new()
        {
            Size = (uint)sizeof(WintrustData), UiChoice = 2 /* WTD_UI_NONE */,
            RevocationChecks = 0 /* WTD_REVOKE_NONE */, Choice = choice, Subject = subject,
            StateAction = 1 /* WTD_STATEACTION_VERIFY */,
            ProviderFlags = 0x1010 /* WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL */,
        };

    [StructLayout(LayoutKind.Sequential)]
    internal struct WintrustData
    {
        public uint Size;
        public void* PolicyCallback, SipClient;
        public uint UiChoice, RevocationChecks, Choice;
        public void* Subject;
        public uint StateAction;
        public nint StateData;
        public char* UrlReference;
        public uint ProviderFlags, UiContext;
        public void* SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WintrustFileInfo
    {
        public uint Size;
        public char* Path;
        public nint File;
        public Guid* KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WintrustCatalogInfo
    {
        public uint Size, CatalogVersion;
        public char* CatalogPath, MemberTag, MemberPath;
        public nint MemberFile;
        public byte* CalculatedHash;
        public uint HashLength;
        public nint CatalogContext, Admin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CatalogInfo
    {
        public uint Size;
        public fixed char Path[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte* info, uint size);

    [LibraryImport("crypt32.dll", EntryPoint = "CryptSIPRetrieveSubjectGuid", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptSIPRetrieveSubjectGuid(char* path, SafeFileHandle file, Guid* subject);

    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust")]
    private static partial int WinVerifyTrust(nint window, Guid* action, WintrustData* data);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminAcquireContext2", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminAcquireContext2(out nint admin, Guid* subsystem, char* algorithm, void* policy, uint flags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminCalcHashFromFileHandle2", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminCalcHashFromFileHandle2(nint admin, SafeFileHandle file, uint* size, byte* hash, uint flags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminEnumCatalogFromHash", SetLastError = true)]
    private static partial nint CryptCATAdminEnumCatalogFromHash(nint admin, byte* hash, uint size, uint flags, nint* previous);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATCatalogInfoFromContext", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATCatalogInfoFromContext(nint catalog, CatalogInfo* info, uint flags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminReleaseCatalogContext")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminReleaseCatalogContext(nint admin, nint catalog, uint flags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminReleaseContext")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptCATAdminReleaseContext(nint admin, uint flags);
}
