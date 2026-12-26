using Avalonia.Headless.XUnit;
using FileCat.App.Services;
using FileCat.Core.State;

namespace FileCat.App.Tests;

public sealed class SharedStateDesktopTests
{
    [AvaloniaFact]
    public void Desktop_history_autosave_merges_disjoint_edits_and_reports_a_collision()
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-shared-state-app", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = AppPaths.Resolve(dataRoot: root);
            using var first = AppServices.CreateForPaths(paths);
            using var second = AppServices.CreateForPaths(paths);
            var notices = new List<string>();
            second.StateSaveFailed += text => notices.Add(text);

            first.History.CommandLine.Add("ls");
            second.History.Masks.Add("*.log");
            first.SaveHistory();
            second.SaveHistory();
            var saved = ReadHistory(paths.HistoryFile);
            Assert.Equal(["ls"], saved.CommandLine);
            Assert.Equal(["*.log"], saved.Masks);

            first.History.CommandLine.Add("pwd");
            second.History.CommandLine.Add("date");
            first.SaveHistory();
            second.SaveHistory();
            Assert.Single(notices);
            Assert.Contains("CommandLine", notices[0], StringComparison.Ordinal);
            saved = ReadHistory(paths.HistoryFile);
            Assert.Equal(["ls", "pwd"], saved.CommandLine);
            Assert.Equal(["*.log"], saved.Masks);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static HistoryState ReadHistory(string path) =>
        JsonFileStore.Load(path, StateJsonContext.Default.HistoryState,
            HistoryState.CurrentSchema, () => new HistoryState(), out _);
}
