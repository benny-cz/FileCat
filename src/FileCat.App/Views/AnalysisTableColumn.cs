namespace FileCat.App.Views;

/// <summary>The columns of an analysis table, in their order. The same in the table of a live scan and of a saved analysis.</summary>
internal enum AnalysisTableColumn
{
    Mark,
    Name,
    /// <summary>The measure that the view shows; its heading is the measure's own name.</summary>
    Measure,
    Share,
    FileSize,
    Files,
    State,
}
