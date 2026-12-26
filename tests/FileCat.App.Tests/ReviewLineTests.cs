using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.App.Tests;

/// <summary>
/// The labels and paths that stand out in a review. The dialog finds them in the parts of a text, so they stand out in a
/// language whose labels, quotation marks and arrows it does not know, as they do in English.
/// </summary>
public sealed class ReviewLineTests
{
    private const string Pseudo = "qps-ploc";
    private const string Source = @"C:\review\a long folder\old name.txt", Target = @"D:\backup\new name.txt";

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData(Pseudo)]
    public void A_path_after_a_label_stands_out(string language)
    {
        using var _ = Loc.UseForTest(language);
        var line = OverlayDialogService.ReviewLine(RegistryMsg.FileText(PathValue.Local(Source)));

        Assert.Equal([Source], Paths(line));
        var label = Runs(line)[0];
        Assert.Equal(FontWeight.SemiBold, label.FontWeight);
        Assert.EndsWith(":", label.Text, StringComparison.Ordinal);
        Assert.Equal(RegistryMsg.File(PathValue.Local(Source)), string.Concat(Runs(line).Select(run => run.Text)));
    }

    [AvaloniaTheory]
    [InlineData("en", @"C:\review\folder\a.txt")]
    [InlineData("en", "/home/review/folder/a.txt")]
    [InlineData("en", @"\\server\share\folder\a.txt")]
    [InlineData(Pseudo, @"C:\review\folder\a.txt")]
    [InlineData(Pseudo, "/home/review/folder/a.txt")]
    [InlineData(Pseudo, @"\\server\share\folder\a.txt")]
    public void Whole_paths_between_quotation_marks_stand_out(string language, string path)
    {
        using var _ = Loc.UseForTest(language);
        var line = OverlayDialogService.ReviewLine(JobsMsg.UndoMoveBackText(PathValue.Shown(path), PathValue.Shown(path)));

        Assert.Equal([path, path], Paths(line));
        Assert.Equal(["a.txt", "a.txt"], Runs(line).Where(run => run.FontWeight == FontWeight.Bold).Select(run => run.Text!));
    }

    /// <summary>A place inside an archive is a name in the middle of a question, and a drive's letter is no label.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData(Pseudo)]
    public void A_name_in_a_sentence_and_a_drive_letter_do_not_stand_out(string language)
    {
        using var _ = Loc.UseForTest(language);
        Assert.Empty(Runs(OverlayDialogService.ReviewLine(ArchiveMemberCommandsMsg.MoveIntoFolderQuestionText(new PathValue("docs/new", PathSyntax.Slash)))));
        Assert.Empty(Runs(OverlayDialogService.ReviewLine(RegistryMsg.ReplaceExportQuestionText(PathValue.Local(Source)))));
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData(Pseudo)]
    public void Both_sides_of_an_arrow_stand_out_in_a_list(string language)
    {
        using var _ = Loc.UseForTest(language);
        var route = Fmt.Route(DialogText.WholePath(Source), DialogText.WholePath(Target));

        Assert.Equal([Source, Target], Paths(OverlayDialogService.ReviewLine(Fmt.Bullets([route]))));
        Assert.Empty(Runs(OverlayDialogService.ReviewLine(route)));
    }

    /// <summary>What a recovery reads is a disk or a drive, which stands out although it is no path.</summary>
    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData(Pseudo)]
    public void The_source_of_a_recovery_stands_out(string language)
    {
        using var _ = Loc.UseForTest(language);
        var line = RecoveryMsg.SourcePointText(LocalizedText.Foreign("sample disk"));

        Assert.StartsWith("sample disk", Assert.Single(Paths(OverlayDialogService.ReviewLine(new(line, OverlayLineKind.Source)))), StringComparison.Ordinal);
        Assert.Empty(Paths(OverlayDialogService.ReviewLine(line)));
    }

    /// <summary>A whole question in a dialog: its lines keep their paths, whichever line break the text has.</summary>
    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData(Pseudo, false)]
    [InlineData(Pseudo, true)]
    public async Task A_dialog_finds_the_paths_of_its_text(string language, bool withKeyPoints)
    {
        using var _ = Loc.UseForTest(language);
        var host = new Grid();
        var window = new Window { Width = 900, Height = 700, Content = host };
        window.Show();
        var dialogs = new OverlayDialogService(host, () => null);
        try
        {
            var message = DialogText.Paragraphs(
                Fmt.Lines(MainWindowMsg.PendingSourceText(PathValue.Local(Source)), MainWindowMsg.PendingTargetText(PathValue.Local(Target))),
                LocalizedText.Rendered("First line.\r\nSecond line."),
                Fmt.Bullets([Fmt.Route(DialogText.WholePath(Source), DialogText.WholePath(Target))]));
            var pending = withKeyPoints ? dialogs.ConfirmReviewAsync("Title", message, [MainWindowMsg.PendingSourceText(PathValue.Local(Source))])
                : dialogs.ConfirmAsync("Title", message);
            Dispatcher.UIThread.RunJobs();
            var blocks = host.GetVisualDescendants().OfType<DialogCard>().Single().GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();

            string[] expected = [Source, Target, Source, Target];
            Assert.Equal(withKeyPoints ? [Source, .. expected] : expected, blocks.SelectMany(Paths));
            Assert.Contains(blocks, block => block.Text is { } text && text.Contains("First line.") && !text.Contains("Second line."));
            Assert.Contains(blocks, block => block.Text is { } text && text.Contains("Second line.") && !text.Contains("First line."));
            dialogs.CancelAll();
            Assert.False(await pending);
        }
        finally
        {
            dialogs.CancelAll();
            window.Close();
        }
    }

    private static Run[] Runs(SelectableTextBlock line) => [.. (line.Inlines ?? []).OfType<Run>()];

    /// <summary>The paths that stand out: the folder and the name after it, which is bold.</summary>
    private static IEnumerable<string> Paths(SelectableTextBlock line)
    {
        string folder = string.Empty;
        foreach (var run in Runs(line))
        {
            if (run.FontWeight == FontWeight.Bold)
            {
                yield return folder + run.Text;
                folder = string.Empty;
            }
            else folder = run.FontWeight == FontWeight.SemiBold && !run.Text!.TrimEnd().EndsWith(':') ? run.Text : string.Empty;
        }
    }
}
