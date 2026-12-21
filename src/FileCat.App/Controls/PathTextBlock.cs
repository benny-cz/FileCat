using Avalonia.Controls;
using Avalonia.Media.TextFormatting;
using FileCat.App.Services;

namespace FileCat.App.Controls;

/// <summary>
/// Text that contains paths and wraps only after their separators: <see cref="TextBlock.Text"/>, the accessible name and
/// any copy stay the plain text, and only the drawn layout gets the break opportunities of
/// <see cref="Formatters.WrappablePath"/>. Unicode line breaking otherwise leaves "C:" alone on a line and splits names.
/// </summary>
internal sealed class PathTextBlock : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override TextLayout CreateTextLayout(string? text) =>
        base.CreateTextLayout(text is null ? null : Formatters.WrappablePath(text));
}
