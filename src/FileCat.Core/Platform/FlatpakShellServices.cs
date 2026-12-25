using System.Runtime.Versioning;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Platform;

/// <summary>
/// The desktop services of FileCat's Flatpak: files, folders and addresses open through the desktop's portals, which use
/// the system's own programs or ask for one; nothing here starts a program itself. No call waits: what fails afterwards
/// comes back through <see cref="RequestFailed"/>.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FlatpakShellServices : PortableShellServices
{
    private readonly Lock _gate = new();
    private bool _keepAwake;
    private string? _awake;
    private Task _awakeWork = Task.CompletedTask;

    public override event Action<LocalizedText>? RequestFailed;

    /// <summary>The programs GIO lists here are the sandbox's; the portal asks with the system's.</summary>
    public override IFileApplications? FileApplications => null;

    public override bool AsksForProgram => true;

    public override void Open(string path) => Ask(reason => PlatformMsg.CouldNotOpenItemText(Name(path), reason), () =>
    {
        if (IsAddress(path)) DesktopPortal.OpenAddress(path);
        else DesktopPortal.Open(path, ask: false);
    });

    public override void OpenAsking(string path) =>
        Ask(reason => PlatformMsg.CouldNotOpenItemText(Name(path), reason), () => DesktopPortal.Open(path, ask: true));

    public override void Reveal(string path) =>
        Ask(reason => PlatformMsg.CouldNotShowInFileManagerText(Name(path), reason), () => DesktopPortal.ShowInFolder(path));

    public override void OpenTerminal(string directory, string shell) => throw Fault.New<IOException>(FlatpakSandbox.NoHostPrograms(HostProgramUse.Terminals));

    public override void RunInTerminal(string directory, string command, string shell) => OpenTerminal(directory, shell);

    /// <summary>Best effort, as elsewhere: a desktop without this portal sleeps when it wants to.</summary>
    public override void SetKeepAwake(bool keepAwake)
    {
        lock (_gate)
        {
            if (_keepAwake == keepAwake) return;
            _keepAwake = keepAwake;
            _awakeWork = _awakeWork.ContinueWith(_ => Apply(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        void Apply()
        {
            bool wanted;
            lock (_gate) wanted = _keepAwake;
            if (wanted == _awake is not null) return;
            try
            {
                if (wanted) _awake = DesktopPortal.KeepAwake(PlatformMsg.FileOperationsRunning);
                else
                {
                    string handle = _awake!;
                    _awake = null;
                    DesktopPortal.LetSleep(handle);
                }
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException) { }
        }
    }

    public override LocalizedText? ConnectNetworkDrive(nint owner) => Network.SmbTools.OpenSharesElsewhere;

    public override LocalizedText? SignIn(string server, nint owner) => Network.SmbTools.OpenSharesElsewhere;

    // Each on a thread of its own: a request lasts as long as the person chooses a program.
    private void Ask(Func<LocalizedText, LocalizedText> failure, Action request) => _ = Task.Factory.StartNew(() =>
    {
        try { request(); }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException) { RequestFailed?.Invoke(failure(ErrorText.ForPeople(ex))); }
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static bool IsAddress(string path) => path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Name(string path) => IsAddress(path) ? path : Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } name ? name : path;
}
