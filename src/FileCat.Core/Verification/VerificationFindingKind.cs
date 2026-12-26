namespace FileCat.Core.Verification;

/// <summary>What a verified file's text says beside its outcome (<see cref="VerifiedFile.FindingKind"/>).</summary>
public enum VerificationFindingKind
{
    /// <summary>More than the outcome, and nothing that code has to know.</summary>
    None,
    /// <summary>The outcome again and no more ("missing", "could not be read", "not checked").</summary>
    OutcomeOnly,
    /// <summary>A checksum file lists it as a file, and a folder has its name.</summary>
    FolderNotFile,
    /// <summary>It was there when it was chosen or planned, and is gone.</summary>
    NotThereAnyMore,
}
