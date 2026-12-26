using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Tests;

/// <summary>
/// The integrity level that keeps FileCat away from what the ordinary account can change. FileCat reads it from the token
/// itself, and here .NET's own class for an identity reads it a second time.
/// </summary>
public sealed unsafe class WindowsTokenAuthorityTests
{
    private const string LevelPrefix = "S-1-16-";
    private const int High = 0x3000;

    [Fact]
    public void This_process_has_the_level_that_its_identity_has()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(WindowsTokenAuthority.IsHighIntegrity);
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Equal(LevelOf(identity.AccessToken) >= High, WindowsTokenAuthority.IsHighIntegrity);
    }

    [Theory]
    [InlineData(0x0000)] // untrusted
    [InlineData(0x1000)] // low
    [InlineData(0x2000)] // medium
    [InlineData(0x2100)] // medium plus
    [InlineData(0x2FFF)]
    [InlineData(0x3000)] // high
    public void The_token_in_effect_decides(int level)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Integrity levels are Windows'.");
        using var identity = WindowsIdentity.GetCurrent();
        int own = LevelOf(identity.AccessToken);
        Assert.SkipUnless(level <= own, "Windows gives no token a higher level than the process has.");

        bool isHigh = WindowsTokenAuthority.IsHighIntegrity; // Everything that the thread will need is loaded.
        using var token = WithLevel(identity.AccessToken, level);
        Assert.Equal(level, LevelOf(token));
        Assert.Equal(level >= High, WindowsIdentity.RunImpersonated(token, () => WindowsTokenAuthority.IsHighIntegrity));
        Assert.Equal(isHigh, WindowsTokenAuthority.IsHighIntegrity);
    }

    [SupportedOSPlatform("windows")]
    private static int LevelOf(SafeAccessTokenHandle token)
    {
        byte* label = stackalloc byte[256];
        Assert.True(GetTokenInformation(token, 25, label, 256, out _), new Win32Exception().Message);
        string sid = new SecurityIdentifier(*(nint*)label).Value;
        Assert.StartsWith(LevelPrefix, sid, StringComparison.Ordinal);
        return int.Parse(sid.AsSpan(LevelPrefix.Length));
    }

    [SupportedOSPlatform("windows")]
    private static SafeAccessTokenHandle WithLevel(SafeAccessTokenHandle token, int level)
    {
        Assert.True(DuplicateTokenEx(token, 0x2000000 /* MAXIMUM_ALLOWED */, 0, 2 /* SecurityImpersonation */, 2 /* TokenImpersonation */, out var copy),
            new Win32Exception().Message);
        byte[] sid = new byte[SecurityIdentifier.MaxBinaryLength];
        var identifier = new SecurityIdentifier(LevelPrefix + level);
        identifier.GetBinaryForm(sid, 0);
        fixed (byte* bytes = sid)
        {
            var label = (Sid: (nint)bytes, Attributes: 0x20 /* SE_GROUP_INTEGRITY */);
            Assert.True(SetTokenInformation(copy, 25, &label, sizeof(nint) * 2 + identifier.BinaryLength), new Win32Exception().Message);
        }
        return copy;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, void* buffer, int length, out int needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int informationClass, void* buffer, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, nint attributes, int impersonation, int type, out SafeAccessTokenHandle copy);
}
