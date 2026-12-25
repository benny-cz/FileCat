using System.Security.Cryptography;
using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed partial class ArchiveCapturedInputsTests
{
    private static ArchiveAssessment CabSource(byte[] bytes)
    {
        string revision = Convert.ToHexString(SHA256.HashData(bytes));
        var catalog = StrictCabCatalog.Read(new MemoryStream(bytes, writable: false), revision, Ct);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3);
        return new(StrictCabCatalog.Manifest(profile, catalog, Ct), revision, bytes.Length, revision)
        { FolderWitnesses = catalog.Witnesses };
    }

    [Fact]
    public void Cabinet_review_requires_the_exact_directory_and_time_consents()
    {
        using var captured = new ArchiveCapturedInputs();
        var file = new Source(1) { Modified = new(100, 0) };
        captured.Capture(1, file.Open, Ct);
        captured.CaptureDirectory(2, _ => Folder(2), Ct);
        captured.Seal(Ct);
        var profile = ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored);
        var review = ArchiveWorkflowReview.Prepare(profile, null, captured, [], [],
            [new("kept.txt", ArchiveMemberType.File, 1), captured.DirectoryAddition("empty/", 2)], 0, Ct);
        var omitted = Assert.Throws<ArchiveWriteException>(() => review.CreatePlan(false, true, Ct));
        Assert.Equal("Review the folders a cabinet does not store before continuing.", omitted.Message); // CAB-RV-G2
        Assert.Equal("CAB-RV-G2", omitted.Data[CabTexts.RefusalIdKey]);
        var adjusted = Assert.Throws<ArchiveWriteException>(() => review.CreatePlan(false, true, Ct,
            cab: new ArchiveCabConsents(true, false)));
        Assert.Equal("Review the times a cabinet cannot store before continuing.", adjusted.Message); // CAB-RV-G3
        Assert.Equal("CAB-RV-G3", adjusted.Data[CabTexts.RefusalIdKey]);
        var plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct,
            cab: new ArchiveCabConsents(true, true)));
        Assert.Contains(2, plan.OmittedDirectoryIds);
        Assert.Equal(1, plan.Facts.OmittedDirectories);
        Assert.Equal(1, plan.Facts.AdjustedTimes);
    }

    [Fact]
    public void A_directory_only_CAB_request_is_refused_before_planning()
    {
        using var captured = new ArchiveCapturedInputs();
        captured.CaptureDirectory(2, _ => Folder(2), Ct);
        captured.Seal(Ct);
        var error = Assert.Throws<ArchiveWriteException>(() => ArchiveWorkflowReview.Prepare(
            ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored), null, captured, [], [],
            [captured.DirectoryAddition("empty/", 2)], 0, Ct));
        Assert.Equal(CabUiText.Text("CAB-OP-09"), error.Message);
        Assert.Equal("CAB-OP-09", error.Data[CabTexts.RefusalIdKey]);
        Assert.Equal(CabUiText.Text("CAB-OP-09"), ArchiveWriteMessages.Attached(error));
    }

    [Fact]
    public void Captured_CAB_directories_are_kept_or_omitted_from_the_final_file_names()
    {
        var source = CabSource(CabFixtures.B1().Build());
        using (var captured = new ArchiveCapturedInputs())
        {
            var file = new Source(1) { Modified = new(1577836800, 0) };
            captured.Capture(1, file.Open, Ct);
            captured.CaptureDirectory(2, _ => Folder(2), Ct);
            captured.CaptureDirectory(3, _ => Folder(3), Ct);
            captured.CaptureDirectory(4, _ => Folder(4), Ct);
            captured.Seal(Ct);
            var review = ArchiveWorkflowReview.Prepare(source.Manifest.Profile, source, captured, [], [],
                [captured.DirectoryAddition("s/", 2), captured.DirectoryAddition("n/", 3),
                    captured.DirectoryAddition("empty/", 4), new("n/x.txt", ArchiveMemberType.File, 1)], 0, Ct);
            var plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct,
                cab: new ArchiveCabConsents(true, false)));
            Assert.Equal([4], plan.OmittedDirectoryIds);
            Assert.Equal(["empty/"], plan.Facts.OmittedDirectorySamples);
            Assert.Equal(1, plan.Facts.OmittedDirectories);
            Assert.Equal(3, plan.Directories.Count);
            Assert.Contains(plan.Expected.Members, member => member.Name == "n/x.txt");
        }

        using (var captured = new ArchiveCapturedInputs())
        {
            captured.CaptureDirectory(2, _ => Folder(2), Ct);
            captured.Seal(Ct);
            var edits = source.Manifest.Members.Where(member => member.Name.StartsWith("s/", StringComparison.Ordinal))
                .Select(member => new ArchiveTransformEdit(ArchiveChangeKind.Delete,
                    new(source.CatalogRevision, member.Name, member.Type, member.Occurrence))).ToArray();
            Assert.Equal(2, edits.Length);
            var addition = captured.DirectoryAddition("s/", 2);
            var refusal = Assert.Throws<ArchiveWriteException>(() => ArchiveWorkflowReview.Prepare(
                source.Manifest.Profile, source, captured, [], [], [addition], 0, Ct));
            Assert.Equal("CAB-OP-09", refusal.Data[CabTexts.RefusalIdKey]);
            var review = ArchiveWorkflowReview.Prepare(source.Manifest.Profile, source, captured, edits, [],
                [addition], 0, Ct);
            var plan = Assert.IsType<ArchiveCabTransformPlan>(review.CreatePlan(false, true, Ct,
                cab: new ArchiveCabConsents(true, false)));
            Assert.Equal([2], plan.OmittedDirectoryIds);
            Assert.Equal(["s/"], plan.Facts.OmittedDirectorySamples);
            Assert.DoesNotContain(plan.Expected.Members, member => member.Name.StartsWith("s/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Vanished_directory_scan_excludes_intentional_folder_changes()
    {
        var vanished = ArchiveCabTransformPlan.VanishedDirectories(
            ["a/b/old", "a/c/last", "x/y/file", "x/z/file"], ["a/b/new", "x/z/file"], ["a/c"], 5);
        Assert.Equal(1, vanished.Count);
        Assert.Equal(["x/y"], vanished.Samples);
    }
}
