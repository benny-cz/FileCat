using System.Runtime.Versioning;
using FileCat.Core.Platform;
using FileCat.Core.State;

/// <summary>
/// One request of FileCat's Flatpak to the desktop's portals, in a process of its own: GIO keeps one session bus for a
/// process's whole life, and these tests give theirs a private one.
/// </summary>
[SupportedOSPlatform("linux")]
internal static class DesktopPortalHarness
{
    internal static int Run(string[] request)
    {
        FlatpakSandbox.Activate();
        try
        {
            switch (request)
            {
                case ["open", var path]: DesktopPortal.Open(path, ask: false); break;
                case ["ask", var path]: DesktopPortal.Open(path, ask: true); break;
                case ["show", var path]: DesktopPortal.ShowInFolder(path); break;
                case ["address", var address]: DesktopPortal.OpenAddress(address); break;
                case ["setting", var group, var key]: Console.WriteLine(DesktopPortal.ReadSetting(group, key) ?? "(not said)"); break;
                case ["secret", var what, .. var more]:
                    // Several steps in one process: what one of them opens serves the next.
                    var secrets = SecretServiceStore.TryCreate() ?? throw new IOException("libsecret is not installed.");
                    const string item = "FileCat/desktop-portal-harness";
                    foreach (string step in (string[])[what, .. more])
                    {
                        try
                        {
                            if (step == "kept") Console.WriteLine(secrets.IsPersistent);
                            else if (step == "read") Console.WriteLine(secrets.Read(item) ?? "(nothing saved)");
                            else if (step == "read-quietly") Console.WriteLine(secrets.ReadWithoutAsking(item) ?? "(nothing saved)");
                            else if (step == "forget") secrets.Delete(item);
                            else secrets.Write(item, step, "FileCat's test");
                        }
                        catch (SecretStoreLockedException ex) { Console.WriteLine("locked: " + ex.Message); }
                    }
                    break;
                case ["awake"]:
                    // As the app does while operations run: on, on again, off, each without waiting for the desktop.
                    var shell = new FlatpakShellServices();
                    shell.SetKeepAwake(true);
                    shell.SetKeepAwake(true);
                    Console.ReadLine();
                    shell.SetKeepAwake(false);
                    Console.ReadLine();
                    break;
                case ["shell", var path]:
                    // Through the app's own service: the call returns at once, and what failed comes back as a sentence.
                    var failed = new TaskCompletionSource<string>();
                    var services = new FlatpakShellServices();
                    services.RequestFailed += message => failed.SetResult(message.ToString());
                    services.Open(path);
                    Console.WriteLine(failed.Task.Wait(TimeSpan.FromSeconds(30)) ? failed.Task.Result : "(no failure)");
                    break;
                default: return 2;
            }
            Console.WriteLine("done");
            return 0;
        }
        catch (IOException ex)
        {
            Console.WriteLine("failed: " + ex.Message);
            return 1;
        }
    }
}
