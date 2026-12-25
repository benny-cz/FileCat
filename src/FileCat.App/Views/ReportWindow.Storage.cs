using Avalonia.Controls;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Views;

public sealed partial class ReportWindow
{
    // These actions apply to the immutable snapshot the window opens. A new snapshot requires a new review.
    internal void ConfigureStorageReview([DisplayText] string exactReport, Func<Task> saveCalls, Func<Task>? acknowledge)
    {
        _refresh.IsVisible = false;
        void Add([DisplayText] string label, Func<Task> run)
        {
            var button = new Button { Content = label };
            button.Click += async (_, _) =>
            {
                // l10n: same-process (the text that this window was opened with, rendered once)
                if (_reading is not null || _text != exactReport)
                { _status.Text = ReportsMsg.WaitForSnapshot; return; }
                button.IsEnabled = false;
                try { await run(); }
                finally { if (!_closing.IsCancellationRequested) button.IsEnabled = true; }
            };
            _actions.Children.Add(button);
        }
        Add(ReportsMsg.SaveCallDetails, saveCalls);
        if (acknowledge is not null) Add(ReportsMsg.AcknowledgeHistory, acknowledge);
    }
}
