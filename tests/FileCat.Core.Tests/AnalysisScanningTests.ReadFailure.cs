using FileCat.Core.Analysis;
using FileCat.Core.Threading;

namespace FileCat.Core.Tests;

// I-01: an unread item keeps the class of the operating-system error that left it unread.
public sealed partial class AnalysisScanningTests
{
    [Fact]
    public void ReadFailuresAreClassifiedByTypeThenByTheirOperatingSystemError()
    {
        Assert.Equal(AnalysisReadReason.AccessDenied, AnalysisReadFailure.Classify(new UnauthorizedAccessException()));
        Assert.Equal(AnalysisReadReason.NotFound, AnalysisReadFailure.Classify(new DirectoryNotFoundException()));
        Assert.Equal(AnalysisReadReason.NotFound, AnalysisReadFailure.Classify(new FileNotFoundException()));
        Assert.Equal(AnalysisReadReason.NameTooLong, AnalysisReadFailure.Classify(new PathTooLongException()));
        Assert.Equal(AnalysisReadReason.Unknown, AnalysisReadFailure.Classify(new IOException("No cause recorded.")));
        Assert.Equal(AnalysisReadReason.Unknown, AnalysisReadFailure.Classify(new InvalidOperationException()));

        // A Win32 error carried as its HRESULT names its class on every platform.
        (int Win32, AnalysisReadReason Reason)[] win32 =
        [
            (5, AnalysisReadReason.AccessDenied), (3, AnalysisReadReason.NotFound), (32, AnalysisReadReason.InUse),
            (21, AnalysisReadReason.DeviceUnavailable), (1167, AnalysisReadReason.DeviceUnavailable), (1921, AnalysisReadReason.LinkLoop),
            (206, AnalysisReadReason.NameTooLong), (1117, AnalysisReadReason.IoError), (87, AnalysisReadReason.Unknown)
        ];
        foreach (var (code, reason) in win32)
            Assert.Equal(reason, AnalysisReadFailure.Classify(new IOException("Win32 " + code, unchecked((int)0x80070000) | code)));

        // A native backend's unavailable entry keeps its cause; one that changed before it was read is gone, whatever error said so.
        Assert.Equal(AnalysisReadReason.AccessDenied, AnalysisReadFailure.Classify(
            new AnalysisEntryUnavailableException(MeasurementState.Failed, "entry-metadata-unavailable") { HResult = unchecked((int)0x80070005) }));
        Assert.Equal(AnalysisReadReason.NotFound, AnalysisReadFailure.Classify(
            new AnalysisEntryUnavailableException(MeasurementState.Changed, "entry-changed-before-observation") { HResult = unchecked((int)0x800705AA) }));

        if (OperatingSystem.IsWindows())
        {
            // Windows I/O errors that are not HRESULTs of Win32 errors stay unknown rather than being read as errno values.
            Assert.Equal(AnalysisReadReason.Unknown, AnalysisReadFailure.Classify(new IOException("errno-like", 13)));
            return;
        }
        // On Unix .NET reports the raw errno as the HResult of an I/O error, and the native backend does the same.
        bool linux = OperatingSystem.IsLinux();
        (int Errno, AnalysisReadReason Reason)[] unix =
        [
            (13, AnalysisReadReason.AccessDenied), (1, AnalysisReadReason.AccessDenied), (2, AnalysisReadReason.NotFound),
            (16, AnalysisReadReason.InUse), (5, AnalysisReadReason.IoError), (6, AnalysisReadReason.DeviceUnavailable),
            (linux ? 40 : 62, AnalysisReadReason.LinkLoop), (linux ? 36 : 63, AnalysisReadReason.NameTooLong),
            (linux ? 116 : 70, AnalysisReadReason.DeviceUnavailable), (22, AnalysisReadReason.Unknown)
        ];
        foreach (var (errno, reason) in unix)
            Assert.Equal(reason, AnalysisReadFailure.Classify(new IOException("errno " + errno, errno)));
    }

    [Fact]
    public void ReadFailureCodesRoundTripAndOlderCodesReadAsUnknown()
    {
        foreach (var reason in Enum.GetValues<AnalysisReadReason>())
        {
            string code = AnalysisReadFailure.Code(reason);
            Assert.StartsWith("enumeration-", code, StringComparison.Ordinal);
            Assert.Equal(reason, AnalysisReadFailure.Reason(code));
            var (text, advice) = AnalysisReadFailure.Describe(code);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.EndsWith(".", advice, StringComparison.Ordinal);
        }
        // An unknown cause keeps the code every earlier inventory and history recorded.
        Assert.Equal("enumeration-unavailable", AnalysisReadFailure.Code(AnalysisReadReason.Unknown));
        Assert.Equal("enumeration-access-denied", AnalysisReadFailure.Code(new UnauthorizedAccessException()));
        Assert.Equal("Access denied", AnalysisReadFailure.Describe("enumeration-access-denied").Reason);
        Assert.Equal("Couldn't be read", AnalysisReadFailure.Describe("enumeration-unavailable").Reason);
        Assert.Equal(AnalysisReadReason.Unknown, AnalysisReadFailure.Reason("enumeration-from-a-later-version"));
        Assert.Equal(AnalysisReadReason.Unknown, AnalysisReadFailure.Reason("depth-limit"));
        Assert.Equal("Too deep", AnalysisReadFailure.Describe("depth-limit").Reason);
        Assert.Equal("Drive not responding", AnalysisReadFailure.Describe("device-not-responding").Reason);
    }

    [Fact]
    public async Task AFolderThatCannotBeListedRecordsWhyInItsIssue()
    {
        Ordinary(); using var io = new DeviceIoScheduler();
        var source = new FakeBackend(5) { FailAfter = 2, Failure = () => new UnauthorizedAccessException("Listing refused.") };
        using var session = new AnalysisCoordinator(io).Start([source]);
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var s = session.Snapshot(); AnalysisValidation.Validate(s, TestContext.Current.CancellationToken);
        Assert.Equal(NamespaceCoverage.Partial, s.Coverage);
        var issue = Assert.Single(s.Issues, i => i.Code.StartsWith("enumeration-", StringComparison.Ordinal));
        Assert.Equal("enumeration-access-denied", issue.Code);
        Assert.Equal(s.Nodes.Single(n => n.ParentId == 0).Id, issue.NodeId);
        // The entries read before the refusal are kept.
        Assert.Equal(2, s.Nodes.Count(n => n.Kind == AnalysisKind.File));
    }
}
