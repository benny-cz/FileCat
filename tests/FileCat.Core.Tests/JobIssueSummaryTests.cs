using System.Globalization;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Tests;

/// <summary>The one line a finished job's notice shows: its most serious issue and how many others there are.</summary>
public sealed class JobIssueSummaryTests
{
    private static JobIssue Warning(string path, string message) => new(IssueSeverity.Warning, path, LocalizedText.Rendered(message), StepOutcome.Committed);

    [Theory]
    [InlineData("/remote/.fc-123-1", "Warning: A partial copy is left on the server. Path: /remote/.fc-123-1")]
    [InlineData("", "Warning: A partial copy is left on the server.")]
    public void Accessible_issue_summary_names_the_reason_and_complete_path_without_record_fields(string path, string expected)
    {
        var issue = Warning(path, "A partial copy is left on the server.");
        Assert.Equal(expected, issue.AccessibleSummary);
        Assert.DoesNotContain("TimeUtc", issue.AccessibleSummary);
    }

    [Fact]
    public void Repeated_warnings_are_counted_and_an_error_comes_first()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Null(JobIssue.Summarize([new JobIssue(IssueSeverity.Info, "a", LocalizedText.Rendered("Skipped a link."), StepOutcome.Skipped)]));

            // One item: its name is said, unless the message already names it.
            Assert.Equal("photo.jpg: Security metadata lost.", JobIssue.Summarize([Warning(@"D:\out\photo.jpg", "Security metadata lost.")]));
            Assert.Equal("Could not read /srv/a.txt.", JobIssue.Summarize([Warning("/srv/a.txt", "Could not read /srv/a.txt.")]));

            // The same warning for many files is one message with a count, not the first file's alone.
            var many = Enumerable.Range(0, 1000).Select(i => Warning($"D:\\out\\f{i}.txt", "Security metadata lost.")).ToList();
            Assert.Equal("1,000 items: Security metadata lost.", JobIssue.Summarize(many));

            // An error outranks earlier warnings, and the rest are counted.
            many.Add(new JobIssue(IssueSeverity.Error, "/srv/b.txt", LocalizedText.Rendered("Not copied: the disk is full."), StepOutcome.Failed));
            Assert.Equal("b.txt: Not copied: the disk is full. 1,000 other issues.", JobIssue.Summarize(many));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
    /// <summary>What makes two issues the same is the message, not the words that it had in one language.</summary>
    [Fact]
    public void Equal_issues_are_grouped_under_a_pseudo_language()
    {
        var english = Enumerable.Range(0, 3).Select(i => Lost($"/srv/{i}.txt")).ToList();
        string words = JobsMsg.SecurityMetadataLostDownloadOriginMark;
        using var language = Loc.UseForTest("qps-ploc");
        var issues = english.Concat(Enumerable.Range(3, 2).Select(i => Lost($"/srv/{i}.txt"))).Append(Named("/srv/b.txt", "b.txt")).ToList();
        string summary = JobIssue.Summarize(issues)!;
        Assert.Contains(JobsMsg.SameIssueItems(5, JobsMsg.SecurityMetadataLostDownloadOriginMarkText), summary);
        Assert.Contains(JobsMsg.OtherIssues(1), summary);
        Assert.DoesNotContain(words, summary);

        static JobIssue Lost(string path) => new(IssueSeverity.Warning, path, JobsMsg.SecurityMetadataLostDownloadOriginMarkText, StepOutcome.Committed);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void Path_is_not_repeated_when_the_message_names_it(string language)
    {
        using var scope = Loc.UseForTest(language);
        // The message names the item by its name or by its whole path: nothing is put before it.
        foreach (var issue in new[] { Named("/srv/photos/b.txt", "b.txt"), Placed("/srv/photos/b.txt", "/srv/photos/b.txt") })
            Assert.Equal(issue.Message.ToString(), JobIssue.Summarize([issue])!.ToString());

        // It names another item, or none.
        foreach (var issue in new[] { Named("/srv/photos/b.txt", "photos"), new(IssueSeverity.Warning, "/srv/photos/b.txt", JobsMsg.SecurityMetadataLostDownloadOriginMarkText, StepOutcome.Committed) })
            Assert.Equal(Fmt.LabelValue(LocalizedText.Of(MessageArg.Name("b.txt")), issue.Message).ToString(), JobIssue.Summarize([issue])!.ToString());

        static JobIssue Placed(string path, string named) => new(IssueSeverity.Warning, path, EditMsg.MemberInArchiveText(new PathValue("a", PathSyntax.Slash), new PathValue(named, PathSyntax.Slash)), StepOutcome.Committed);
    }

    private static JobIssue Named(string path, string name) => new(IssueSeverity.Warning, path, FileSystemMsg.ItemNamedNameAlreadyExistsText(name), StepOutcome.Failed);
}
