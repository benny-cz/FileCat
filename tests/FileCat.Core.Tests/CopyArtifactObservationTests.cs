using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class CopyArtifactObservationTests
{
    [Fact]
    public void Interrupted_direct_copy_retains_its_birth_stamped_receipt()
    {
        if (!OperatingSystem.IsLinux() || ProcessAuthority.IsElevatedOrRoot) return;
        string root = Directory.CreateTempSubdirectory("filecat-copy-receipt-").FullName;
        try
        {
            string source = Path.Join(root, "source.bin");
            string destination = Path.Join(root, "destination");
            string artifact = Path.Join(destination, "source.bin");
            Directory.CreateDirectory(destination);
            File.WriteAllBytes(source, [0x41, 0x00, 0x61]);
            File.WriteAllBytes(artifact, [0x41]);
            using var opened = File.OpenHandle(artifact, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(opened)).Identity.ToString();
            var request = new JobRequest
            {
                Kind = JobKind.Copy,
                Sources = [ItemRef.ForFileSystemPath(source, EntryKind.File)],
                Destination = Location.FileSystem(destination),
            };
            using (var journal = JobJournal.Create(Path.Join(root, "journals"),
                new Job(request, LocalizedText.Rendered("Interrupted direct copy"), "device", [source], [artifact])))
                journal.CopyArtifactCreated(source, artifact, artifact, identity, birth, 3);
            var interrupted = Assert.Single(JournalRecovery.Scan(Path.Join(root, "journals"), prune: false));
            var receipt = Assert.Single(interrupted.CopyArtifacts);
            Assert.Equal(birth, receipt.BirthStamp);
            Assert.Equal(3, receipt.ExpectedLength);
            Assert.Equal(CopyArtifactPresence.Matching, CopyArtifactObservation.Observe(receipt));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Recorded_direct_artifact_is_only_observed_at_its_current_no_follow_path()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Directory.CreateTempSubdirectory("filecat-copy-observe-").FullName;
        try
        {
            string path = Path.Join(root, "copy.bin");
            string displaced = Path.Join(root, "held.bin");
            File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
            string identity = Assert.IsType<UnixStat>(UnixFiles.Stat(path)).Identity.ToString();
            using var opened = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string? birth = UnixFiles.LinuxBirthStamp(opened);
            if (birth is null) { Assert.Skip("This filesystem has no statx birth time."); return; }
            var receipt = new CopyArtifactReceipt("source", path, path, identity, birth);
            Assert.Equal(CopyArtifactPresence.Matching, CopyArtifactObservation.Observe(receipt));
            Assert.Equal(CopyArtifactPresence.Different, CopyArtifactObservation.Observe(receipt with
            {
                BirthStamp = new string('0', birth.Length),
            }));
            string alias = Path.Join(root, "linked-parent");
            Directory.CreateSymbolicLink(alias, root);
            Assert.Equal(CopyArtifactPresence.Unavailable,
                CopyArtifactObservation.Observe(receipt with { Artifact = Path.Join(alias, "copy.bin") }));
            Directory.Delete(alias);

            File.Move(path, displaced);
            File.WriteAllBytes(path, [0x41, 0x00, 0x61]);
            Assert.Equal(CopyArtifactPresence.Different, CopyArtifactObservation.Observe(receipt));

            File.Delete(path);
            File.CreateSymbolicLink(path, displaced);
            Assert.Equal(CopyArtifactPresence.Different, CopyArtifactObservation.Observe(receipt));

            File.Delete(path);
            Assert.Equal(CopyArtifactPresence.Unavailable, CopyArtifactObservation.Observe(receipt));
            Assert.Equal(CopyArtifactPresence.Unavailable, CopyArtifactObservation.Observe(receipt with { Identity = "" }));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
