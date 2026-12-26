using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Tests;

namespace FileCat.Core.Tests;

public sealed class ArchiveInputAttributesCaptureTests
{
    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Theory]
    [InlineData(0x1a4, 0x20)] // 0644
    [InlineData(0x1ed, 0x20)] // 0755
    [InlineData(0x124, 0x21)] // 0444
    [InlineData(0x16d, 0x21)] // 0555
    public void Unix_capture_stores_archive_and_read_only_from_the_owner_s_write_bit(int mode, int expected)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix native capture.");
        using var temporary = new TempDir();
        string root = UnixFiles.RealPath(temporary.Path)!;
        string path = Path.Combine(root, "input");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetUnixFileMode(path, (UnixFileMode)mode);
        using var directory = UnixArchiveDirectory.Open(root);
        using var captured = new ArchiveCapturedInputs();
        directory.CaptureSource(captured, 1, "input", TestContext.Current.CancellationToken);
        captured.Seal(TestContext.Current.CancellationToken);
        Assert.Equal(expected, Assert.Single(captured.Inputs).DosAttributes);
    }

    [Fact]
    public void The_observation_passes_the_value_to_its_input_and_Matches_ignores_it()
    {
        var original = new ArchiveFileObservation(new("identity", 1, Sha([1])), "parent", "input", new string('A', 64),
            ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.LinuxOriginUrl), new ArchiveTimestamp(0, 0), 0x1a4);
        var attributed = original with { DosAttributes = 0x27 };
        Assert.Null(original.Input(1).DosAttributes);
        Assert.Equal(0x27, attributed.Input(1).DosAttributes);
        Assert.True(original.Matches(attributed));
        Assert.True(attributed.Matches(original));
    }

    [Fact]
    public void An_owned_edit_input_carries_no_DosAttributes()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix native capture.");
        using var temporary = new TempDir();
        string root = UnixFiles.RealPath(temporary.Path)!;
        string path = Path.Combine(root, "edit");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetUnixFileMode(path, (UnixFileMode)0x124);
        using var directory = UnixArchiveDirectory.Open(root);
        using var ordinary = new ArchiveCapturedInputs();
        directory.CaptureSource(ordinary, 1, "edit", TestContext.Current.CancellationToken);
        ordinary.Seal(TestContext.Current.CancellationToken);
        Assert.Equal(0x21, Assert.Single(ordinary.Inputs).DosAttributes);

        using var projected = new ArchiveCapturedInputs();
        projected.SetCabEditDescriptor(new(new(new string('A', 64), "member", ArchiveMemberType.File, 0), 3, Sha([1, 2, 3])));
        directory.CaptureSource(projected, 1, "edit", TestContext.Current.CancellationToken);
        projected.Seal(TestContext.Current.CancellationToken);
        Assert.Null(Assert.Single(projected.Inputs).DosAttributes);
        Assert.Null(projected.Bindings[1].Reviewed.DosAttributes);
        projected.Bindings[1].File.Review(projected.Bindings[1].Reviewed, TestContext.Current.CancellationToken);

        using var changed = new ArchiveCapturedInputs();
        changed.SetCabEditDescriptor(new(new(new string('A', 64), "member", ArchiveMemberType.File, 0), 3, Sha([9, 8, 7])));
        Assert.Equal(ArchiveWriteReason.SourceChanged, Assert.Throws<ArchiveWriteException>(() =>
            directory.CaptureSource(changed, 1, "edit", TestContext.Current.CancellationToken)).Reason);
    }

    [Fact]
    public void A_path_backed_CAB_edit_projects_attributes_through_job_selection()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Unix native selection.");
        using var temporary = new TempDir();
        string root = UnixFiles.RealPath(temporary.Path)!;
        string path = Path.Combine(root, "edit");
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetUnixFileMode(path, (UnixFileMode)0x124);
        var baseline = new ArchiveBaseline(1, 1, Sha([9]));
        var native = new ArchiveFileObservation(new("archive", 1, Sha([9])), "parent", "archive",
            new string('B', 64), ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.LinuxOriginUrl),
            new ArchiveTimestamp(0, 0), 0x1a4);
        var plan = new ArchivePlan(Path.Combine(root, "archive.cab"), baseline,
            [new(ArchiveChangeKind.Replace, "member", path, Ordinal: 0)],
            Profile: ArchiveWriteProfile.ForCab(ArchiveCabMethod.Stored))
        {
            NativeBaseline = native,
            ReviewedManifestDigest = Sha([8]),
            CabEdit = new(new(Sha([9]), "member", ArchiveMemberType.File, 0), 3, Sha([1, 2, 3])),
        };
        var planning = new ArchiveJobPlanning(plan, TestContext.Current.CancellationToken);
        using var selection = planning.CaptureInputs(UnixArchiveSelectionTree.Open, TestContext.Current.CancellationToken);
        Assert.NotNull(selection);
        Assert.Null(Assert.Single(selection.Inputs.Inputs).DosAttributes);
        Assert.Null(selection.Inputs.Bindings[1].Reviewed.DosAttributes);
        selection.Inputs.Bindings[1].File.Review(selection.Inputs.Bindings[1].Reviewed, TestContext.Current.CancellationToken);
    }
}
