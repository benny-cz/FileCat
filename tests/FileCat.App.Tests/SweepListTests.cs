using FileCat.Core.Commands;
using FileCat.Screenshots;

namespace FileCat.App.Tests;

/// <summary>
/// What a sweep of FileCat.Screenshots leaves out and what it shows (docs/design/localization/TESTS.md §5.1). A list that
/// names a command which no longer exists, or a sample that differs, would make two reports incomparable without a word.
/// </summary>
public sealed class SweepListTests
{
    private static readonly IReadOnlyList<(string Command, string Reason)> Skips = SweepSkips.Read(Path.Combine(AppContext.BaseDirectory, "TestData", SweepSkips.FileName));

    [Fact]
    public void Every_skipped_ID_is_a_registered_command_with_a_reason_of_three_words()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.NotEmpty(Skips);
        Assert.All(Skips, skip =>
        {
            Assert.NotNull(registry.Get(skip.Command));
            Assert.True(skip.Reason.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3, $"{skip.Command}: \"{skip.Reason}\"");
        });
    }

    [Fact]
    public void No_ID_is_listed_twice() => Assert.Equal(Skips.Count, Skips.Select(skip => skip.Command).Distinct(StringComparer.Ordinal).Count());

    [Fact]
    public void At_most_30_commands_are_skipped() => Assert.InRange(Skips.Count, 1, 30);

    [Fact]
    public void Sample_folder_has_the_listed_entries()
    {
        string folder = Path.Combine(Path.GetTempPath(), "filecat-sample-" + Guid.NewGuid().ToString("N"));
        try
        {
            SampleFolder.Create(folder);
            var found = new DirectoryInfo(folder);
            Assert.Equal(["Archive", "Documents", "Проекты", "מסמכים", "文档"], SampleFolder.Folders);
            Assert.Equal(SampleFolder.Folders.Order(StringComparer.Ordinal), found.GetDirectories().Select(entry => entry.Name).Order(StringComparer.Ordinal));
            Assert.All(found.GetDirectories(), entry => Assert.Equal(new DateTime(2026, 3, 1, 9, 30, 0), entry.LastWriteTime));

            var files = found.GetFiles().ToDictionary(entry => entry.Name, StringComparer.Ordinal);
            Assert.Equal(30, files.Count);
            Assert.Equal((0L, new DateTime(2026, 1, 2, 12, 1, 0)), (files["alpha.txt"].Length, files["alpha.txt"].LastWriteTime));
            Assert.Equal((3_221_225_472L, new DateTime(2026, 1, 15, 12, 14, 0)), (files["november.vhd"].Length, files["november.vhd"].LastWriteTime));
            Assert.Equal((5L, new DateTime(2026, 1, 31, 12, 30, 0)), (files["emoji 🙂.txt"].Length, files["emoji 🙂.txt"].LastWriteTime));
            Assert.Equal(200, Assert.Single(files.Keys, name => name.StartsWith("sierra-", StringComparison.Ordinal)).Length);
            Assert.Equal(4_413_583_771L, files.Values.Sum(file => file.Length));
            Assert.True(SampleFolder.IsWhole(folder));

            files["bravo.md"].LastWriteTime = new DateTime(2026, 1, 1);
            Assert.False(SampleFolder.IsWhole(folder));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("alpha.txt")]
    [InlineData("Проект план.docx")]
    [InlineData(@"C:\Temp\sample")]
    [InlineData("/tmp/sample")]
    [InlineData("1,048,576")]
    [InlineData("1\u202F048\u202F576")]
    [InlineData("100%")]
    [InlineData("10.0 MB")]
    [InlineData("1/2/2026 12:01:00 PM")]
    [InlineData("02.01.2026 12:01")]
    [InlineData("9:30:00 AM")]
    [InlineData("Ctrl+Shift+P")]
    [InlineData("F5")]
    public void Names_numbers_and_values_are_data(string text) => Assert.True(Data.Holds(text));

    [Theory]
    [InlineData("Copy")]
    [InlineData("5 folders, 30 files")]
    [InlineData("Copy \"alpha.txt\"")]
    [InlineData("1 item")]
    [InlineData("Ctrl-click opens it")]
    [InlineData("Free: 10.0 MB")]
    public void Wording_is_no_data(string text) => Assert.False(Data.Holds(text));

    private static readonly SweepData Data = SweepData.Read(Path.Combine(AppContext.BaseDirectory, "TestData", SweepData.FileName));
}
