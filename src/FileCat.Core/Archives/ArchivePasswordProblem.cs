namespace FileCat.Core.Archives;

/// <summary>What an archive refusal says about the archive's password.</summary>
public enum ArchivePasswordProblem
{
    None,
    /// <summary>The archive is protected, and its existing password was not given.</summary>
    ExistingPasswordNeeded,
}
