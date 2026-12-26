namespace FileCat.App.Views;

/// <summary>Which rows of a text comparison are searched: the shown text of both files or of one, all rows or those that differ.</summary>
internal enum SearchedRows { Both, Left, Right, ChangedInBoth, ChangedInLeft, ChangedInRight }

/// <summary>Which items of two compared folders are listed.</summary>
internal enum FolderDifferenceFilter { Differences, LeftOnly, RightOnly, LeftNewer, RightNewer, Different, Undecided, Everything }
