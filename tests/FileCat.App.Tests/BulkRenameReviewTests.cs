using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Diagnostics;
using FileCat.App.Views;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;

namespace FileCat.App.Tests;

public sealed class BulkRenameReviewTests
{
    [AvaloniaFact]
    public void Maximum_accepted_batch_keeps_every_mapping_and_a_bounded_visual_list()
    {
        const int count = 50_000;
        string root = Path.Combine(Path.GetTempPath(), "rename-maximum-review");
        var rows = Enumerable.Range(0, count).Select(index =>
        {
            string oldName = $"item{index:00000}.txt";
            return new RenamePreview(
                ItemRef.ForFileSystemPath(Path.Combine(root, oldName), EntryKind.File),
                oldName, $"reviewed{index:00000}.txt",
                index == count - 1 ? LocalizedText.Rendered("Destination already exists.") : null);
        }).ToArray();
        var review = new BulkRenameReview();
        var window = new Window { Width = 800, Height = 500, Content = review };
        try
        {
            window.Show();
            window.UpdateLayout();
            var stopwatch = Stopwatch.StartNew();
            review.SetRows(rows);
            window.UpdateLayout();
            stopwatch.Stop();
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Publishing {count:N0} already planned rows blocked the UI for {stopwatch.Elapsed}.");
            Assert.Equal(count, review.AllRows.Count);
            Assert.Equal(count, review.ShownRows.Count);
            var list = review.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(count, list.ItemCount);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);

            var problems = review.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, "Problems (1)"));
            problems.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(count - 1, Assert.Single(review.ShownRows).Index);
            var detail = review.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Full old and new paths of selected rename");
            Assert.Contains(Path.Combine(root, "item49999.txt"), detail.Text);
            Assert.Contains(Path.Combine(root, "reviewed49999.txt"), detail.Text);
            Assert.Contains("Destination already exists.", detail.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Ordinary_long_full_paths_grow_the_detail_instead_of_hiding_the_destination()
    {
        // This is a layout-only fixture: keep its path length stable even when a test runner uses a deeply nested
        // temporary directory. No file is created at this synthetic path.
        string root = Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "rename-review", new string('a', 35), new string('b', 25));
        var item = ItemRef.ForFileSystemPath(Path.Combine(root, "a.txt"), EntryKind.File);
        var planned = BulkRenamePlanner.Preview([item], new RenameRules("reviewed_[C]"), _ => false);
        var review = new BulkRenameReview();
        review.SetRows(planned);
        var window = new Window { Width = 500, Height = 800, Content = review };
        try
        {
            window.Show();
            window.UpdateLayout();
            var detail = review.GetVisualDescendants().OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "Full old and new paths of selected rename");
            var presenter = Assert.Single(detail.GetVisualDescendants().OfType<TextPresenter>());
            Assert.True(presenter.TextLayout.TextLines.Count >= 4);
            Assert.InRange(detail.Bounds.Height, 76, 160);
            Assert.True(detail.Bounds.Height >= presenter.TextLayout.Height,
                $"The complete ordinary mapping should fit without an inner vertical scroll: " +
                $"detail {detail.Bounds.Height}, text {presenter.TextLayout.Height}, " +
                $"lines {presenter.TextLayout.TextLines.Count}.");
            Assert.Contains(Path.Combine(root, "reviewed_1.txt"), detail.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Previous_and_next_expose_each_full_mapping_and_follow_the_filtered_result()
    {
        string root = Path.Combine(Path.GetTempPath(), "rename-navigation");
        var items = new[] { "a.txt", "b.txt", "c.txt" }
            .Select(name => ItemRef.ForFileSystemPath(Path.Combine(root, name), EntryKind.File)).ToArray();
        var planned = BulkRenamePlanner.Preview(items, new RenameRules("review_[C]"), _ => false);
        var review = new BulkRenameReview();
        review.SetRows(planned);
        var window = new Window { Width = 760, Height = 560, Content = review };
        try
        {
            window.Show();
            window.UpdateLayout();
            var list = review.GetVisualDescendants().OfType<ListBox>().Single();
            var previous = review.GetVisualDescendants().OfType<Button>().Single(b =>
                AutomationProperties.GetName(b) == "Previous rename mapping");
            var next = review.GetVisualDescendants().OfType<Button>().Single(b =>
                AutomationProperties.GetName(b) == "Next rename mapping");
            var position = review.GetVisualDescendants().OfType<TextBlock>().Single(b =>
                AutomationProperties.GetLiveSetting(b) == AutomationLiveSetting.Polite);
            var details = review.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Full old and new paths of selected rename");
            Assert.True(review.Children.IndexOf(details) < review.Children.IndexOf(list),
                "The full mapping must precede the tall preview list so it remains reachable in a narrow review.");
            Assert.True(details.Bounds.Y < list.Bounds.Y);
            Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(details));
            Assert.False(previous.IsEnabled);
            Assert.True(next.IsEnabled);
            Assert.Contains(Path.Combine(root, "b.txt"), AutomationProperties.GetHelpText(next));
            Assert.StartsWith("1 of 3 shown", position.Text);
            Assert.Contains(Path.Combine(root, "a.txt"), position.Text);
            Assert.Contains(Path.Combine(root, "review_1.txt"), position.Text);
            Assert.Equal(position.Text, AutomationProperties.GetName(position));
            Assert.Equal(160, position.MaxWidth);
            Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, position.TextTrimming);

            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, Assert.IsType<BulkRenameReview.Row>(list.SelectedItem).Index);
            Assert.StartsWith("2 of 3 shown", position.Text);
            Assert.Contains(Path.Combine(root, "b.txt"), details.Text);
            Assert.Contains(Path.Combine(root, "b.txt"), position.Text);
            Assert.Contains(Path.Combine(root, "review_2.txt"), position.Text);
            Assert.True(previous.IsEnabled);
            Assert.Contains(Path.Combine(root, "a.txt"), AutomationProperties.GetHelpText(previous));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("3 of 3 shown", position.Text);
            Assert.False(next.IsEnabled);
            previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("2 of 3 shown", position.Text);

            var search = review.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Search rename preview");
            search.Text = "c.txt";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(review.ShownRows);
            Assert.StartsWith("1 of 1 shown", position.Text);
            Assert.Contains(Path.Combine(root, "c.txt"), position.Text);
            Assert.False(previous.IsEnabled);
            Assert.False(next.IsEnabled);

            search.Text = "no matching mapping";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(review.ShownRows);
            Assert.Equal("No rename mappings match the current preview filter.", position.Text);
            Assert.Equal("No rename mappings match the current preview filter.",
                         AutomationProperties.GetName(position));
            Assert.Equal(string.Empty, details.Text);
            Assert.False(previous.IsEnabled);
            Assert.False(next.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_collision_after_two_thousand_is_directly_reachable_without_realizing_every_row()
    {
        string root = Path.Combine(Path.GetTempPath(), "rename-review");
        var items = Enumerable.Range(0, 3001).Select(i => ItemRef.ForFileSystemPath(
            Path.Combine(root, $"item{i:0000}.txt"), EntryKind.File)).ToArray();
        var planned = BulkRenamePlanner.Preview(items, new RenameRules("new_[C]"),
            path => Path.GetFileName(path) == "new_2501.txt");
        Assert.Single(planned, row => row.Problem is not null);

        var review = new BulkRenameReview();
        review.SetRows(planned);
        var window = new Window { Width = 800, Height = 500, Content = review };
        try
        {
            window.Show();
            window.UpdateLayout();
            var list = review.GetVisualDescendants().OfType<ListBox>().Single();
            Assert.Equal(planned.Count, list.ItemCount);
            Assert.Equal(planned.Count, review.AllRows.Count);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);

            var problems = review.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Problems (1)"));
            problems.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(review.ShownRows);
            Assert.Equal(2500, review.ShownRows[0].Index);
            var details = review.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Full old and new paths of selected rename");
            Assert.Contains("item2500.txt", details.Text);
            Assert.Contains("new_2501.txt", details.Text);
            Assert.Contains("Problem:", details.Text);

            var filter = review.GetVisualDescendants().OfType<ComboBox>().Single();
            filter.SelectedIndex = 2;
            Assert.Equal(planned.Count, review.ShownRows.Count); // A blocked proposal still changed its proposed name.
            var search = review.GetVisualDescendants().OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Search rename preview");
            search.Text = "item2500";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(review.ShownRows);
            Assert.Equal(2500, review.ShownRows[0].Index);

            var withSecondProblem = planned.ToArray();
            withSecondProblem[2800] = withSecondProblem[2800] with { Problem = LocalizedText.Rendered("Another destination is occupied.") };
            review.SetRows(withSecondProblem);
            search.Text = "OCCUPIED"; // The search finds a row by what its problem says, too.
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2800, Assert.Single(review.ShownRows).Index);
            search.Text = string.Empty;
            filter.SelectedIndex = 1;
            var first = review.ShownRows.Single(r => r.Index == 2500);
            list.SelectedItem = first;
            review.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Next problem"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2800, Assert.IsType<BulkRenameReview.Row>(list.SelectedItem).Index);
        }
        finally { window.Close(); }
    }
}
