using System.Security.AccessControl;
using System.Security.Principal;
using FileCat.Core.Analysis;
using FileCat.Core.Threading;
using FileCat.Platform.Windows.Analysis;

namespace FileCat.Platform.Windows.Tests;

public sealed partial class AnalysisWindowsTests
{
    /// <summary>I-01: a folder this account may not list keeps the reason in its issue, and its readable siblings stay.</summary>
    [Fact]
    public async Task AFolderThatMayNotBeListedRecordsAccessDenied()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() || AnalysisAdmission.Refusal() is not null, "Needs ordinary Windows process.");
        string temp = Path.Combine(Environment.CurrentDirectory, ".tmp", "analysis-unlisted-" + Guid.NewGuid().ToString("N"));
        string locked = Path.Combine(temp, "locked");
        Directory.CreateDirectory(locked);
        byte[]? original = null;
        try
        {
            File.WriteAllBytes(Path.Combine(locked, "unseen.bin"), new byte[13]); File.WriteAllBytes(Path.Combine(temp, "seen.bin"), new byte[5]);
            var folder = new DirectoryInfo(locked); var security = folder.GetAccessControl(); original = security.GetSecurityDescriptorBinaryForm();
            using var identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
            folder.SetAccessControl(security);
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(locked));

            using var io = new DeviceIoScheduler(); using var session = new AnalysisCoordinator(io).Start([new WindowsAnalysisBackend(temp)]);
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            var s = session.Snapshot(); AnalysisValidation.Validate(s, TestContext.Current.CancellationToken);
            Assert.Equal(NamespaceCoverage.Partial, s.Coverage);
            var node = s.Nodes.Single(n => n.Name == "locked");
            Assert.Equal(MeasurementState.Known, node.MetadataState);
            var issue = Assert.Single(s.Issues, i => i.NodeId == node.Id);
            Assert.Equal("enumeration-access-denied", issue.Code);
            Assert.Equal("Access denied", AnalysisReadFailure.Describe(issue.Code).Reason);
            Assert.Contains(s.Nodes, n => n.Name == "seen.bin"); Assert.DoesNotContain(s.Nodes, n => n.Name == "unseen.bin");
        }
        finally
        {
            if (original is not null)
            {
                var restored = new DirectorySecurity(); restored.SetSecurityDescriptorBinaryForm(original, AccessControlSections.Access);
                new DirectoryInfo(locked).SetAccessControl(restored);
            }
            Directory.Delete(temp, true);
        }
    }
}
