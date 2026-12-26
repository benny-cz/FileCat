using System.Security.AccessControl;
using Problem = FileCat.Platform.Windows.WindowsUserNamespace.Problem;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The owner and write grants FileCat accepts on its own state folders (storage evidence, EFS setup). A FileCat started
/// as administrator creates them owned by Administrators; the normal FileCat refused every storage job in such a journal
/// folder ("The storage evidence directory is not an invoking-user namespace.", 2026-12-08).
/// </summary>
public sealed class WindowsUserNamespaceTests
{
    private const string User = "S-1-5-21-1000000001-1000000002-1000000003-1001";
    private const string Other = "S-1-5-21-1000000001-1000000002-1000000003-1002";

    private static Problem Check(string sddl)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows security descriptor parsing requires Windows.");
        return WindowsUserNamespace.Check(new RawSecurityDescriptor(sddl.Replace("{U}", User).Replace("{O}", Other)), User);
    }

    [Theory]
    // Made by the normal FileCat: the user owns it, the profile's inherited grants.
    [InlineData("O:{U}G:{U}D:(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;{U})")]
    // Made by a FileCat started as administrator: the reported journal folder, exactly.
    [InlineData("O:BAG:{U}D:(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;{U})")]
    // Provisioned by SYSTEM with a private ACL.
    [InlineData("O:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;{U})")]
    // Reading, inherit-only and deny entries for others change nothing.
    [InlineData("O:BAD:(A;OICIID;FA;;;{U})(A;OICIID;FR;;;WD)(A;OICIIO;FA;;;CO)(D;;FA;;;{O})")]
    public void Folders_owned_by_the_user_SYSTEM_or_Administrators_qualify(string sddl) => Assert.Equal(Problem.None, Check(sddl));

    [Theory]
    // Another ordinary account owns it, so it could rewrite the ACL at any time.
    [InlineData("O:{O}G:{U}D:(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;{U})", nameof(Problem.NotUserNamespace))]
    [InlineData("O:WDD:(A;;FA;;;{U})", nameof(Problem.NotUserNamespace))]
    [InlineData("O:BUD:(A;;FA;;;{U})", nameof(Problem.NotUserNamespace))]
    // No DACL lets anyone change it; an empty one is refused as before.
    [InlineData("O:BAD:NO_ACCESS_CONTROL", nameof(Problem.NotUserNamespace))]
    [InlineData("O:{U}D:", nameof(Problem.NotUserNamespace))]
    // An Administrators owner does not excuse another identity's write grant.
    [InlineData("O:BAD:(A;OICIID;FA;;;SY)(A;OICIID;FA;;;{U})(A;OICIID;0x1301bf;;;{O})", nameof(Problem.ForeignWriter))]
    [InlineData("O:{U}D:(A;;FA;;;{U})(A;;FW;;;AU)", nameof(Problem.ForeignWriter))]
    [InlineData("O:SYD:(A;;FA;;;{U})(A;;WD;;;BU)", nameof(Problem.ForeignWriter))]
    public void Other_owners_and_other_writers_are_refused(string sddl, string expected) => Assert.Equal(expected, Check(sddl).ToString());

    [Theory]
    [InlineData(User, true)]
    [InlineData(WindowsUserNamespace.LocalSystem, true)]
    [InlineData(WindowsUserNamespace.Administrators, true)]
    [InlineData(Other, false)]
    [InlineData("S-1-5-32-545", false)] // Users
    [InlineData("S-1-1-0", false)] // Everyone
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", false)] // TrustedInstaller
    [InlineData(null, false)]
    public void Only_the_user_SYSTEM_and_Administrators_are_trusted_owners(string? owner, bool trusted) =>
        Assert.Equal(trusted, WindowsUserNamespace.IsTrustedOwner(owner, User));
}
