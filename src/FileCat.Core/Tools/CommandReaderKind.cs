namespace FileCat.Core.Tools;

/// <summary>
/// How a reader (<see cref="CommandReaders"/>) parses its words: as a command line it splits into words (a shell's), as a
/// command line it sends to a remote shell (ssh's), as code, as a make variable's value, or as the program it runs (a script
/// made by a process substitution), where no name may go at all.
/// </summary>
internal enum CommandReaderKind
{
    CommandLine,
    Remote,
    Code,
    Make,
    Program,
}
