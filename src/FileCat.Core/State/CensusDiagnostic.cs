using FileCat.Core.Localization;

namespace FileCat.Core.State;

/// <summary>What a process census tells a check of the program: a process and why it counts, or why it cannot be told. People do not read it.</summary>
/// <param name="process">The process's ID; 0 for the list of processes itself.</param>
/// <param name="name">Its name, or the source that could not be read.</param>
public delegate void CensusDiagnostic(int process, [Technical] string name, [Technical] string reason);
