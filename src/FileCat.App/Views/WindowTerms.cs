namespace FileCat.App.Views;

/// <summary>How the line between two panels runs; the texts about it choose their words by it.</summary>
internal enum BoundaryDirection
{
    /// <summary>Between panels that stand above each other.</summary>
    Horizontal,

    /// <summary>Between panels that stand side by side.</summary>
    Vertical,
}

/// <summary>How the files of a panel are ordered by one of its columns, for the entries of the menu "Sort".</summary>
internal enum ColumnOrder
{
    /// <summary>By another column.</summary>
    Other,
    Ascending,
    Descending,
}
