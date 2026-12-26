using System.Security.AccessControl;
using FileCat.Core.Localization;
using FileCat.Core.Records;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// Facts of a file's record that code acts on are known by a key or a flag, not by the words of the report
/// (<c>docs/design/localization/CONVERSION_RULES.md</c> §5).
/// </summary>
public sealed class FieldKeyTests
{
    /// <summary>The report warns when a program set back the time an item was created or modified, and about no other time.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T23_Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);
        long day = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc(), minute = TimeSpan.TicksPerMinute;

        foreach (string key in new[] { NtfsLog.Keys.Created, NtfsLog.Keys.Modified })
        {
            Assert.True(WindowsFileRecords.SetBack(key, day, day - minute - 1));
            Assert.False(WindowsFileRecords.SetBack(key, day, day - minute));
            Assert.False(WindowsFileRecords.SetBack(key, day, day + minute * 2));
            Assert.False(WindowsFileRecords.SetBack(key, day, 0));
            Assert.False(WindowsFileRecords.SetBack(key, 0, day));
        }
        Assert.False(WindowsFileRecords.SetBack(NtfsLog.Keys.MftChanged, day, day - minute * 2));
        Assert.False(WindowsFileRecords.SetBack(NtfsLog.Keys.Accessed, day, day - minute * 2));
    }

    /// <summary>Entries that Windows marks as inherited are counted only while the entries are the same ones.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void T64_Producer_sets_the_value_and_Consumer_decides_by_it(string language)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Security descriptors are read by Windows.");
        using var scope = Loc.UseForTest(language);

        const string Stored = "O:BAG:SYD:(A;;FA;;;SY)(A;;FA;;;BA)";
        Assert.Equal(2, WindowsFileRecords.CompareSecurity(Binary(Stored), Binary("O:BAG:SYD:(A;ID;FA;;;SY)(A;ID;FA;;;BA)")).MarkedInherited);
        var other = WindowsFileRecords.CompareSecurity(Binary(Stored), Binary("O:BAG:SYD:(A;ID;FA;;;SY)(A;ID;FR;;;BA)"));
        Assert.Equal((1, 0), (other.Differences.Count, other.MarkedInherited));

        static byte[] Binary(string sddl)
        {
            var descriptor = new RawSecurityDescriptor(sddl);
            byte[] bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            return bytes;
        }
    }
}
