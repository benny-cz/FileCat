using FileCat.Core.FileSystem;
using FileCat.Core.State;

internal static class MachineLaunchGuardHarness
{
    internal static int Hold(string root)
    {
        using var guard = MachineLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId);
        Console.WriteLine("GUARD_HELD");
        Console.Out.Flush();
        return Console.ReadLine() == "RELEASE" ? 0 : 7;
    }

    internal static int Probe(string root, string marker)
    {
        try
        {
            using var guard = MachineLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId);
            File.WriteAllText(marker, "ADMITTED");
            Console.WriteLine("GUARD_ADMITTED");
            return 0;
        }
        catch (IOException error)
        {
            Console.WriteLine("GUARD_REFUSED: " + error.Message);
            return 3;
        }
    }

    /// <summary>Windows: hold a session-local fixture guard's marker until told to release it (or killed).</summary>
    internal static int HoldWindows(string scope, string marker)
    {
        using var guard = WindowsLaunchGuard.OpenFixture(scope, int.Parse(marker, System.Globalization.CultureInfo.InvariantCulture));
        Console.WriteLine("GUARD_HELD");
        Console.Out.Flush();
        return Console.ReadLine() == "RELEASE" ? 0 : 7;
    }

    /// <summary>Windows: a host start that writes its marker file only after admission.</summary>
    internal static int ProbeWindows(string scope, string marker, string file)
    {
        try
        {
            using var guard = WindowsLaunchGuard.OpenFixture(scope, int.Parse(marker, System.Globalization.CultureInfo.InvariantCulture));
            File.WriteAllText(file, "ADMITTED");
            Console.WriteLine("GUARD_ADMITTED");
            return 0;
        }
        catch (IOException error)
        {
            Console.WriteLine("GUARD_REFUSED: " + error.Message);
            return 3;
        }
    }

    /// <summary>Windows: hold a fixture guard and the account owner's lease (a session-local named object) in this process.</summary>
    internal static int HoldWindowsAccountOwner(string scope, string marker, string ownerScope)
    {
        using var machine = WindowsLaunchGuard.OpenFixture(scope, int.Parse(marker, System.Globalization.CultureInfo.InvariantCulture));
        using var owner = AccountMutationCoordinator.OpenWindowsAfterPermit(machine,
            AccountMutationCoordinator.FixtureWindowsOwnerName(ownerScope));
        using var lease = owner.TryAcquire() ?? throw new IOException("The account owner was not acquired.");
        lease.Verify();
        Console.WriteLine("ACCOUNT_HELD");
        Console.Out.Flush();
        return Console.ReadLine() == "RELEASE" ? 0 : 7;
    }

    /// <summary>macOS: hold a fixture guard's marker (and, with <paramref name="owner"/>, the account owner) until released.</summary>
    internal static int HoldMac(string root, string marker, bool owner)
    {
        using var guard = MacLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId,
            long.Parse(marker, System.Globalization.CultureInfo.InvariantCulture));
        using var account = owner ? AccountMutationCoordinator.OpenMacAfterPermit(guard) : null;
        using var lease = owner ? account!.TryAcquire() ?? throw new IOException("The account owner was not acquired.") : null;
        lease?.Verify();
        Console.WriteLine(owner ? "ACCOUNT_HELD" : "GUARD_HELD");
        Console.Out.Flush();
        return Console.ReadLine() == "RELEASE" ? 0 : 7;
    }

    /// <summary>macOS: a host start that writes its marker file only after admission.</summary>
    internal static int ProbeMac(string root, string marker, string file)
    {
        try
        {
            using var guard = MacLaunchGuard.OpenFixture(root, UnixPermissions.CurrentUserId,
                long.Parse(marker, System.Globalization.CultureInfo.InvariantCulture));
            File.WriteAllText(file, "ADMITTED");
            Console.WriteLine("GUARD_ADMITTED");
            return 0;
        }
        catch (IOException error)
        {
            Console.WriteLine("GUARD_REFUSED: " + error.Message);
            return 3;
        }
    }

    internal static int HoldAccountOwner(string guardRoot, string accountRoot)
    {
        using var machine = MachineLaunchGuard.OpenFixture(guardRoot, UnixPermissions.CurrentUserId);
        using var owner = AccountMutationCoordinator.OpenAfterPermit(machine, accountRoot);
        using var lease = owner.TryAcquire() ?? throw new IOException("The account owner was not acquired.");
        lease.Verify();
        Console.WriteLine("ACCOUNT_HELD");
        Console.Out.Flush();
        return Console.ReadLine() == "RELEASE" ? 0 : 7;
    }
}
