using FileCat.Core.Commands;
using FileCat.Core.Jobs;

namespace FileCat.Terminal.Tests;

/// <summary>Checksums of marked files, comparison with a typed value, and verification of a checksum manifest.</summary>
public sealed class TerminalChecksumTests
{
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string AbcSha384 =
        "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7";

    [Fact]
    public void A_pasted_SHA384_value_is_computed_with_every_kind_and_matches()
    {
        // Every kind includes SHA-384, which a pasted value can name (M-51).
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hash-sha384");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "abc");
        fixture.Start();
        Assert.True(fixture.WaitListed("a.bin"), fixture.Frame());
        fixture.Key("End");
        fixture.Key("H");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done: 1 hashed", StringComparison.Ordinal)), fixture.Frame());
        fixture.Session!.OnPaste(AbcSha384);
        Assert.Contains("SHA-384 is not computed here; Tab computes every kind.", fixture.Frame(), StringComparison.Ordinal);
        fixture.Key("Tab");
        Assert.True(SpinWait.SpinUntil(() => fixture.Frame(200, 40).Contains("MATCH SHA-384 " + AbcSha384, StringComparison.Ordinal),
            TimeSpan.FromSeconds(10)), fixture.Frame(200, 40));
        Assert.Contains("SHA-384 expected.", fixture.Frame(200, 40), StringComparison.Ordinal);
        fixture.Key("Escape");
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void H_hashes_marked_files_compares_a_typed_value_and_computes_every_kind_on_request()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("hash");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "abc");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "");
        Directory.CreateDirectory(Path.Join(fixture.Source, "dir"));
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("b.txt", StringComparison.Ordinal)));
        fixture.Key("A", KeyMods.Ctrl);
        fixture.Key("H");
        Assert.True(fixture.WaitFor(frame => frame.Contains("Done: 2 hashed", StringComparison.Ordinal)), fixture.Frame());
        string frame = fixture.Frame(100, 30);
        Assert.Contains(AbcSha256, frame, StringComparison.Ordinal);
        Assert.Contains("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", frame, StringComparison.Ordinal);
        Assert.Contains("Not hashed: 1 folder.", frame, StringComparison.Ordinal);

        fixture.Session!.OnPaste(AbcSha256.ToUpperInvariant());
        Assert.True(fixture.WaitFor(f => f.Contains("MATCH SHA-256 " + AbcSha256, StringComparison.Ordinal) &&
            f.Contains("DIFF  SHA-256 e3b0c442", StringComparison.Ordinal)), fixture.Frame());

        fixture.Key("A", KeyMods.Alt);
        Assert.True(fixture.WaitFor(f => f.Contains("Done: 2 hashed", StringComparison.Ordinal) &&
            f.Contains("352441c2", StringComparison.Ordinal)), fixture.Frame(100, 40));
        Assert.Contains("900150983cd24fb0d6963f7d28e17f72", fixture.Frame(100, 40), StringComparison.Ordinal);
        // Tab, the plain alternative, goes back to SHA-256 alone.
        fixture.Key("Tab");
        Assert.True(fixture.WaitFor(f => f.Contains("Done: 2 hashed", StringComparison.Ordinal) &&
            !f.Contains("900150983cd24fb0d6963f7d28e17f72", StringComparison.Ordinal) && f.Contains(AbcSha256, StringComparison.Ordinal)),
            fixture.Frame(100, 40));
        fixture.Key("Escape");
        Assert.True(fixture.WaitFor(f => f.Contains("ACTIVE", StringComparison.Ordinal)));
        Assert.Empty(fixture.Journals());
    }

    [Fact]
    public void V_verifies_a_manifest_as_a_read_only_job_with_mismatched_and_missing_files_as_issues()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The private terminal fixture requires Linux."); return; }
        using var fixture = new TerminalSessionFixture("verify");
        File.WriteAllText(Path.Join(fixture.Source, "a.bin"), "abc");
        File.WriteAllText(Path.Join(fixture.Source, "b.txt"), "changed");
        File.WriteAllText(Path.Join(fixture.Source, "SHA256SUMS"),
            $"{AbcSha256}  a.bin\n{new string('0', 64)}  b.txt\n{AbcSha256}  missing.bin\n");
        fixture.Start();
        Assert.True(fixture.WaitFor(frame => frame.Contains("SHA256SUMS", StringComparison.Ordinal)));
        // Names sort case-insensitively: .., a.bin, b.txt, SHA256SUMS.
        fixture.Key("End");
        fixture.Key("V");
        // The job may finish before the next frame, replacing the accepted status with its outcome.
        Assert.True(fixture.WaitIdle(() => fixture.Frame() is var frame && (frame.Contains("verifies \"SHA256SUMS\"", StringComparison.Ordinal) ||
            frame.Contains("1 matches, 1 does not match, 1 missing", StringComparison.Ordinal))), fixture.Frame());
        fixture.Key("F12");
        Assert.True(fixture.WaitFor(frame => frame.Contains(JobState.CompletedWithIssues.Describe(), StringComparison.Ordinal)),
            fixture.Frame());
        fixture.Key("D");
        fixture.Key("I");
        string issues = fixture.Frame(120, 30);
        Assert.True(issues.Contains("b.txt", StringComparison.Ordinal) && issues.Contains("missing.bin", StringComparison.Ordinal), issues);
        Assert.Equal("changed", File.ReadAllText(Path.Join(fixture.Source, "b.txt")));
        Assert.Equal(4, Directory.EnumerateFileSystemEntries(fixture.Source).Count() + 1);
    }
}
