using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Platform;

namespace FileCat.Screenshots;

/// <summary>
/// The desktop as a sweep meets it: what a picture needs is read from the real one, nothing opens on it, and what would
/// differ between two runs or two people has one fixed answer.
/// </summary>
internal sealed class QuietShell(IShellServices desktop) : IShellServices
{
    public IFileApplications? FileApplications => desktop.FileApplications;
    public bool TryGetTypeIcon(string name, bool isDirectory, int size, out int width, out int height, out byte[] bgra) =>
        desktop.TryGetTypeIcon(name, isDirectory, size, out width, out height, out bgra);
    public string? GetTypeName(string name, bool isDirectory) => desktop.GetTypeName(name, isDirectory);
    public bool CanOpenRecycleBin => desktop.CanOpenRecycleBin;

    public bool IsElevated => false;
    public ProcessAccount Account { get; } = new("person", AccountRights.Standard);
    public IReadOnlyList<CloudSyncRoot> CloudSyncRoots => [];
    public bool? RecycleBinHasItems() => false;
    public string ToUncPath(string path) => path;

    public void Open(string path) { }
    public void Reveal(string path) { }
    public bool ShowProperties(string path, nint owner = 0) => true;
    public void OpenTerminal(string directory, string shell) { }
    public void RunInTerminal(string directory, string command, string shell) { }
    public void SetKeepAwake(bool keepAwake) { }
    public void SetShutdownBlock(nint owner, string? reason) { }
    public LocalizedText? ConnectNetworkDrive(nint owner) => null;
    public LocalizedText? DisconnectNetworkDrive(nint owner) => null;
    public LocalizedText? SignIn(string server, nint owner) => null;
    public void OpenRecycleBin() { }
}
