using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Core.Tools;

namespace FileCat.App.Views;

/// <summary>Reusable, nonexecuting argument-vector preview for a selected Settings tool draft.</summary>
internal sealed class ToolInvocationPreview
{
    private const int LongestResult = 16384;

    private readonly TextBox _arguments;
    private readonly Func<(ToolDefinition? Tool, LocalizedText? Error)> _snapshot;
    private readonly TextBox _sample;
    private readonly SelectableTextBlock _result;
    private int _generation;
    private bool _hasPreview;

    public ToolInvocationPreview(PreviewedTool kind, TextBox arguments, Func<(ToolDefinition? Tool, LocalizedText? Error)> snapshot, string sampleFolder)
    {
        _arguments = arguments;
        _snapshot = snapshot;
        _sample = new TextBox { Text = SampleIn(sampleFolder) };
        AutomationProperties.SetName(_sample, SettingsMsg.PreviewFileName(kind));
        _result = new SelectableTextBlock
        {
            Text = SettingsMsg.ArgumentBoundariesHint,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 520,
        };
        AutomationProperties.SetName(_result, SettingsMsg.InvocationPreviewName(kind));
        var tokens = new ComboBox { ItemsSource = ToolLauncher.Placeholders, SelectedIndex = 0, MinWidth = 145 };
        AutomationProperties.SetName(tokens, SettingsMsg.ArgumentTokenName(kind));
        var add = new Button { Content = SettingsMsg.AddToolToken(kind) };
        add.Click += (_, _) =>
        {
            if (tokens.SelectedItem is not string token) return;
            if (!ToolTextGrammar.TryParseArguments(_arguments.Text, out var values, out var error))
            {
                _result.Text = Fmt.LabelValue(SettingsMsg.ArgumentsFieldText, error!);
                AutomationProperties.SetHelpText(_arguments, error);
                _arguments.Focus();
                return;
            }
            values.Add(token);
            _arguments.Text = ToolTextGrammar.FormatArguments(values);
            AutomationProperties.SetHelpText(_arguments, null);
            _arguments.Focus();
        };
        var preview = new Button { Content = SettingsMsg.PreviewToolInvocation(kind) };
        preview.Click += async (_, _) =>
        {
            int request = ++_generation;
            _hasPreview = true;
            var owner = TopLevel.GetTopLevel(preview);
            if (owner is null) return;
            var sample = _sample.Text ?? string.Empty;
            if (!Path.IsPathFullyQualified(sample))
            {
                _result.Text = SettingsMsg.EnterPreviewPathText;
                return;
            }
            var (tool, error) = _snapshot();
            if (tool is null)
            {
                _result.Text = error ?? SettingsMsg.SelectCommandFirstText;
                return;
            }
            _result.Text = SettingsMsg.CheckingInvocation;
            var output = await Task.Run(() => Describe(tool, sample, Path.GetTempPath(), SettingsMsg.PreviewTruncatedText));
            if (request == _generation && ReferenceEquals(TopLevel.GetTopLevel(preview), owner)) _result.Text = output;
        };
        _sample.TextChanged += (_, _) => Retire();
        View = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                DialogLayout.Actions(tokens, add),
                new TextBlock { Text = SettingsMsg.PreviewFileLabel },
                _sample,
                preview,
                _result,
            },
        };
    }

    public Control View { get; }

    public void Retire()
    {
        _generation++;
        if (_hasPreview) _result.Text = SettingsMsg.PreviewOutOfDate;
    }

    /// <summary>The path of an example file, which need not exist.</summary>
    internal static string SampleIn(string folder) => Path.Combine(folder, SettingsMsg.SampleFileName(".txt"));

    /// <summary>
    /// How a tool would be started for the sample: the program, and each argument on a line of its own, written as JSON so
    /// that its quotation marks, spaces and line breaks can be seen. Nothing is started or written.
    /// </summary>
    /// <param name="whenTruncated">The last line of a result that is too long to show whole.</param>
    internal static LocalizedText Describe(ToolDefinition tool, string sample, string listFolder, LocalizedText whenTruncated, bool isDetectedEditor = false)
    {
        try
        {
            var plan = ToolLauncher.Preview(tool,
                new ToolContext([sample], Path.GetDirectoryName(sample) ?? sample),
                listFolder, out var warning);
            List<LocalizedText?> lines = [SettingsMsg.SampleInvocationText, isDetectedEditor ? SettingsMsg.AutomaticEditorSelectedText : null];
            int left = LongestResult;
            foreach (var (program, arguments) in plan)
            {
                lines.Add(SettingsMsg.PreviewProgramText(PathValue.Local(program)));
                lines.Add(SettingsMsg.PreviewArgumentsText(arguments.Count));
                left -= program.Length;
                for (int i = 0; i < arguments.Count; i++)
                {
                    string value = JsonSerializer.Serialize(arguments[i]);
                    // The number of an argument, the colon and the line's end count too.
                    left -= value.Length + 8;
                    bool fits = left >= 0;
                    lines.Add(Fmt.LabelValue(LocalizedText.Of(MessageArg.Ordinal(i + 1)),
                        LocalizedText.Of(MessageArg.Code(fits ? value : value[..Math.Max(0, value.Length + left)]))));
                    if (!fits) return Fmt.Lines([.. lines, whenTruncated]);
                }
            }
            if (tool.Arguments.Contains("{listfile}")) lines.Add(SettingsMsg.ListFileOnLaunchText);
            return Fmt.Lines([.. lines, warning]);
        }
        catch (Exception ex) when (ex is ToolLaunchException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return SettingsMsg.PreviewFailedText(ErrorText.ForPeople(ex));
        }
    }
}
