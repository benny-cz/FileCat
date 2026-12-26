using FileCat.Core.Localization;

namespace FileCat.App.ViewModels;

/// <summary>What a line of a review says, where the dialog shows it in its own way.</summary>
public enum OverlayLineKind
{
    Plain,
    /// <summary>What happens to items that already exist: the decision of the review.</summary>
    ExistingItems,
    /// <summary>A source and the name it gets, with an arrow between them: both sides are emphasized as paths.</summary>
    SourceToTargetName,
    /// <summary>What is read, after a label: emphasized as a path is, although it can be the name of a disk.</summary>
    Source,
}

/// <summary>One line of a review. A plain text is a line without a meaning of its own.</summary>
public sealed record OverlayLine(LocalizedText Text, OverlayLineKind Kind = OverlayLineKind.Plain)
{
    public static implicit operator OverlayLine(LocalizedText text) => new(text);

    /// <summary>A line that is rendered already.</summary>
    public static implicit operator OverlayLine([DisplayText] string text) => new(LocalizedText.Rendered(text));
}
