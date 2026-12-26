extern alias tool;

using System.Text.Json;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>ratchet</c> (<c>CONVERSION_RULES.md</c> §10), on counts that a test writes itself.</summary>
public sealed class RatchetTests : IDisposable
{
    private const string Record = "eng/localization/ratchet.json";
    private const string JobsFile = "src/FileCat.Core/Jobs/JobManager.cs", ViewFile = "src/FileCat.App/Views/MainWindow.axaml";

    private readonly FixtureRepository _repository = new();

    public RatchetTests()
    {
        _repository.Write("eng/localization/parts.json", """
            {
              "version": 1, "extraComponents": [], "englishOnlyComponents": [], "englishOnlyAssemblies": [],
              "areas": [ { "files": ["src/FileCat.Core/Jobs/**"], "component": "FileCat.Core", "area": "Jobs", "context": "none", "where": "the jobs" } ],
              "parts": [ { "id": "L-B3a", "component": "FileCat.Core", "areas": ["Jobs"] }, { "id": "L-B9a", "files": ["src/FileCat.App/Views/**"] } ]
            }
            """);
        WriteCounts();
        WriteRecord([]);
    }

    public void Dispose() => _repository.Dispose();

    [Fact]
    public void Finding_elsewhere_is_printed_and_does_not_fail()
    {
        WriteRecord(["src/FileCat.Remote/**"]);

        var run = Ratchet();

        Assert.Equal(0, run.ExitCode);
        Assert.Empty(run.Findings);
        Assert.Equal(["FileCat.App: 2 findings, 1 exemptions", "FileCat.Core: 3 findings (record 5), 0 exemptions", "0 errors, 0 warnings, 0 notes"], run.Output);
    }

    [Theory]
    [InlineData("src/FileCat.Core/**", JobsFile)]
    [InlineData(JobsFile, JobsFile)]
    [InlineData("part:L-B3a", JobsFile)]
    [InlineData("part:L-B9a", ViewFile)]
    public void Finding_in_a_converted_glob_fails(string converted, string file)
    {
        WriteRecord([converted]);

        var run = Ratchet();

        Assert.Equal(1, run.ExitCode);
        var finding = Assert.Single(run.Findings);
        Assert.Equal((file, "L10N-RATCHET"), (finding.File, finding.Rule));
        Assert.StartsWith("the file is converted and has ", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_part_is_an_error()
    {
        WriteRecord(["part:L-B99"]);

        Assert.Equal("there is no part L-B99", Assert.Single(Ratchet().Findings).Message);
    }

    [Fact]
    public void Exemptions_above_the_record_fail()
    {
        WriteCounts(exemptions: 2);
        var above = Ratchet();
        Assert.Equal(1, above.ExitCode);
        Assert.Equal((Record, "FileCat.App has 2 exemptions and the record allows 1; whoever adds one raises the record by hand and gives the reason"),
            Assert.Single(above.Findings) is var finding ? (finding.File, finding.Message) : default);

        WriteCounts(exemptions: 0);
        Assert.Equal(0, Ratchet().ExitCode);

        // A project that the record does not know may have none.
        _repository.Write(Record, """{ "schema": 1, "converted": [], "projects": {} }""");
        Assert.Equal(0, Ratchet().ExitCode);
        WriteCounts(exemptions: 1);
        Assert.Equal(1, Ratchet().ExitCode);
    }

    [Fact]
    public void Update_records_counts_and_never_raises_exemptions()
    {
        WriteCounts(exemptions: 2);

        Assert.Equal(1, Ratchet("--update").ExitCode);
        Assert.Equal((2, 1), Recorded("FileCat.App"));
        Assert.Equal((3, 0), Recorded("FileCat.Core"));

        // Findings go down with the conversion, and a new literal in a file that is not converted yet does not raise them.
        WriteCounts(findings: 1, exemptions: 0);
        Assert.Equal(0, Ratchet("--update").ExitCode);
        Assert.Equal((1, 0), Recorded("FileCat.App"));
        WriteCounts(findings: 9, exemptions: 0);
        Assert.Equal(0, Ratchet("--update").ExitCode);
        Assert.Equal((1, 0), Recorded("FileCat.App"));

        // A project that is new gets the numbers that it has.
        _repository.Write(Record, """{ "schema": 1, "converted": [], "projects": {} }""");
        WriteCounts();
        Assert.Equal(0, Ratchet("--update").ExitCode);
        Assert.Equal(("[]", (2, 1)), (Converted(), Recorded("FileCat.App")));
    }

    [Fact]
    public void Without_update_the_record_stays()
    {
        byte[] before = File.ReadAllBytes(_repository.Full(Record));

        Ratchet();

        Assert.Equal(before, File.ReadAllBytes(_repository.Full(Record)));
    }

    [Fact]
    public void Other_configuration_is_refused()
    {
        _repository.Change(CountsFile.DefaultPath, "\"Release\"", "\"Debug\"");

        foreach (string[] options in (string[][])[[], ["--update"]])
        {
            var run = Ratchet(options);
            Assert.Equal((1, CountsFile.DefaultPath), (run.ExitCode, Assert.Single(run.Findings).File));
        }
    }

    [Fact]
    public void Missing_counts_are_an_error()
    {
        File.Delete(_repository.Full(CountsFile.DefaultPath));

        Assert.Equal((CountsFile.DefaultPath, "the file is missing"), Assert.Single(Ratchet().Findings) is var finding ? (finding.File, finding.Message) : default);
    }

    [Fact]
    public void Converted_lists_merge_by_union()
    {
        WriteRecord(["src/FileCat.Recovery/**", "src/FileCat.Remote/**"]);
        string other = _repository.Full("theirs.json");
        File.Copy(_repository.Full(Record), other);
        WriteRecord(["eng/installer/**", "src/FileCat.Remote/**"]);

        Assert.Equal(0, Ratchet("--merge", other).ExitCode);

        Assert.Equal("""["eng/installer/**","src/FileCat.Recovery/**","src/FileCat.Remote/**"]""", Converted());
        Assert.Equal((2, 1), Recorded("FileCat.App"));
        // An entry has a line of its own, so that git merges most branches alone.
        Assert.Contains("  \"converted\": [\n    \"eng/installer/**\",\n    \"src/FileCat.Recovery/**\",\n    \"src/FileCat.Remote/**\"\n  ],\n",
            File.ReadAllText(_repository.Full(Record)), StringComparison.Ordinal);
    }

    [Fact]
    public void All_of_src_after_the_close_out()
    {
        WriteRecord(["src/**", "eng/installer/**", "scanned"]);

        Assert.Equal(["eng/linux/filecat.desktop", ViewFile, JobsFile], Ratchet().Findings.Select(f => f.File));

        // Without the last entry a file outside src that a scanner reads is not covered.
        WriteRecord(["src/**", "eng/installer/**"]);
        Assert.Equal([ViewFile, JobsFile], Ratchet().Findings.Select(f => f.File));
    }

    private ToolRun Ratchet(params string[] options) => FixtureRepository.Run(["ratchet", "--root", _repository.Root, .. options]);

    private void WriteCounts(int findings = 2, int exemptions = 1) => _repository.Write(CountsFile.DefaultPath, $$"""
        {
          "version": 1, "configuration": "Release",
          "projects": { "FileCat.App": { "findings": {{findings}}, "exemptions": {{exemptions}} }, "FileCat.Core": { "findings": 3, "exemptions": 0 } },
          "files": {
            "{{ViewFile}}": { "A-10": 2 },
            "eng/linux/filecat.desktop": { "A-11": 1 },
            "{{JobsFile}}": { "A-01": 2, "A-04": 1 }
          },
          "markers": [ { "file": "{{ViewFile}}", "line": 4, "kind": "technical", "reason": "the product's own name" } ]
        }
        """);

    private void WriteRecord(string[] converted) => _repository.Write(Record, $$"""
        { "schema": 1, "converted": {{JsonSerializer.Serialize(converted)}},
          "projects": { "FileCat.App": { "findings": 2, "exemptions": 1 }, "FileCat.Core": { "findings": 5, "exemptions": 0 } } }
        """);

    private JsonElement Read(string name) => JsonDocument.Parse(File.ReadAllBytes(_repository.Full(Record))).RootElement.GetProperty(name);

    private string Converted() => JsonSerializer.Serialize(Read("converted"));

    private (int Findings, int Exemptions) Recorded(string project) =>
        Read("projects").GetProperty(project) is var count ? (count.GetProperty("findings").GetInt32(), count.GetProperty("exemptions").GetInt32()) : default;
}
