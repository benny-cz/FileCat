using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Platform;
using FileCat.Core.Resources;

namespace FileCat.Platform.Windows;

/// <summary>The Windows adapter set (AI-04): native shell, file operations, drives, and SMB shares.</summary>
public sealed class WindowsPlatform : PortablePlatform
{
    public WindowsPlatform()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Shell = new WindowsShellServices();
        FileOperations = new WindowsFileOperations();
        Secrets = new WindowsCredentialStore();
        HiddenData = new WindowsHiddenData();
        FileRecords = new WindowsFileRecords();
        Ownership = new WindowsOwnership();
        StorageTransforms = WindowsStorageTransforms.CreateRelease();
        Core.Jobs.Junctions.CreateHandler = Junction.Create;
        Core.Jobs.JobExecutors.ExtraExecutors[Core.Jobs.JobKind.Elevated] =
            (job, _, _, journal) => new Elevation.ElevatedJobExecutor(job, journal);
        WindowsRegistryJobs.Register();
        // Opening an EFS file whose key is on a smart card can wait for the person's PIN (I685).
        SystemPrompts.ContentMayAsk = WindowsEfsPrompts.MayAsk;
    }

    /// <summary>Owner window for Shell warnings (e.g. the permanent-deletion warning during recycle).</summary>
    public static void SetOwnerWindow(nint hwnd) => WindowsFileOperations.OwnerWindow = hwnd;

    /// <summary>
    /// "Windows 11 (build 26220, x64)": Windows 11 still reports version 10.0, which read as Windows 10. An x64 FileCat on
    /// an ARM64 computer says it runs emulated there, where the ARM64 package runs natively (D-48).
    /// </summary>
    [Technical]
    public override string Name
    {
        get
        {
            var v = Environment.OSVersion.Version;
            // l10n: technical (the system's own name and version, for records and reports)
            string product = v.Major == 10 ? v.Build >= 22000 ? "Windows 11" : "Windows 10" : $"Windows {v.Major}.{v.Minor}";
            var process = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
            var os = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
            // l10n: technical (the system's own name and version, for records and reports)
            string architecture = process == os ? Architecture(process) : $"{Architecture(process)} emulated on {Architecture(os)}";
            return $"{product} (build {v.Build}, {architecture})";
        }
    }

    [return: Technical]
    private static string Architecture(System.Runtime.InteropServices.Architecture architecture) => architecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "ARM64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        _ => architecture.ToString(),
    };

    public override void RegisterProviders(ProviderRegistry registry)
    {
        base.RegisterProviders(registry);
        registry.Register(new WindowsComputerProvider());
        registry.Register(new NetworkShareProvider());
        registry.Register(new WindowsRegistryProvider());
        // A volume's change journal as a list (D-56).
        registry.Register(new UsnJournalProvider());
        // Phones and cameras over MTP (P8), with uploads, deletes, renames, and folders as jobs.
        registry.Register(new Mtp.MtpProvider());
        Mtp.MtpJobs.Register();
        // The Recycle Bin, read-only: viewed and copied out of; restored and emptied in Windows' own window.
        registry.Register(new RecycleBinProvider());
    }

    /// <summary>
    /// The native tag-bearing listing (F4) is qualified on x64 and on Windows on Arm (N-ENUM, F-ENUM), including the
    /// case-distinct SMB fixture. A process emulated on another architecture keeps the managed route. Both publish the same
    /// names, attributes and batches.
    /// </summary>
    protected override LocalFileSystemProvider CreateFileSystemProvider() => new WindowsFileSystemProvider
    {
        UseNativeEnumeration = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture is
                System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64,
    };
}
