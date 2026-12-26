using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace FileCat.App.Controls;

/// <summary>
/// A control that draws its own text and says which. The layout report of the screenshot tool reads the text blocks of a
/// window by itself; what a control paints it can only learn from the control (docs/design/localization/TESTS.md §5.1).
/// </summary>
internal interface ILayoutReportText
{
    /// <summary>Each text the control shows now, or nothing when it draws no text of its own.</summary>
    IEnumerable<LayoutReportedText> ReportTexts();
}

/// <summary>One text that a control drew.</summary>
/// <param name="Text">The whole text, also when it is shown shortened.</param>
/// <param name="Bounds">Where it stands in the control.</param>
/// <param name="Trimmed">Whether it is shown shortened.</param>
/// <param name="IsData">Whether it is a name, a path, a number or a value and not FileCat's own wording.</param>
internal readonly record struct LayoutReportedText(string Text, Rect Bounds, bool Trimmed, bool IsData);

/// <summary>The texts of a control that knows them only while it draws.</summary>
internal static class DrawnTexts
{
    /// <summary>
    /// Draws a control once more, into a picture that nobody sees, and gives the texts it reported meanwhile. The report
    /// says what is drawn, therefore, and not what a second description of the drawing would say.
    /// </summary>
    internal static IReadOnlyList<LayoutReportedText> Of(Action<DrawingContext, List<LayoutReportedText>> draw)
    {
        var texts = new List<LayoutReportedText>();
        using var picture = new RenderTargetBitmap(new PixelSize(1, 1));
        using (var context = picture.CreateDrawingContext()) draw(context, texts);
        return texts;
    }
}
