using FileCat.Core.Localization;
using FileCat.Core.State;

if (args is not [string socketPath, string operation])
{
    Console.Error.WriteLine("Usage: FileCat.FlatpakBridgeProbe SOCKET_PATH startup|hold|retire|scan");
    return 2;
}

using var admission = LaunchAdmission.OpenFlatpak(FlatpakBridgeGuard.Open(socketPath));
admission.VerifyStartupClaim();
Console.WriteLine("startup=admitted");
admission.ReleaseStartupClaim();
if (operation == "scan")
{
    if (admission.TryEnterScan(out LocalizedText? reason) is not null ||
        reason is null || !reason.ToString().Contains("unavailable", StringComparison.Ordinal))
        throw new IOException("The Flatpak live-device scan was not refused.");
    Console.WriteLine("scan=unavailable");
    return 0;
}
if (operation is "hold" or "retire")
{
    using var work = admission.MutationOwner.TryAcquire() ?? throw new IOException("The account work lease was busy.");
    work.Verify();
    if (operation == "retire")
    {
        admission.Dispose();
        work.Verify();
        Console.WriteLine("owner=disposed");
    }
    Console.WriteLine("work=holding");
    _ = Console.ReadLine();
    work.Verify();
    Console.WriteLine("work=retired");
    return 0;
}
if (operation != "startup") return 2;
using (var work = admission.MutationOwner.TryAcquire() ?? throw new IOException("The account work lease was busy."))
{
    work.Verify();
    Console.WriteLine("work=verified");
}
Console.WriteLine("work=released");
return 0;
