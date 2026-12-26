namespace FileCat.Core.FileSystem;

/// <summary>The step of reading or changing the Finder's hidden mark that macOS refused.</summary>
internal enum FinderHiddenStep
{
    Change,
    OpenParent,
    ReadFlags,
}
