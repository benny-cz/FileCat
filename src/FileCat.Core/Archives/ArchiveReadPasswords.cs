namespace FileCat.Core.Archives;

/// <summary>A password question, without retaining or displaying parser exception details.</summary>
public sealed class ArchiveReadPasswordRequiredException() : IOException("Enter the password to open this archive.");

/// <summary>What archive readers say about members a password protects.</summary>
public static class ArchiveReadPasswords
{
    /// <summary>A protected member of an archive whose password was not entered in this session.</summary>
    public const string LockedMember = "This member is protected by a password. Reread the archive (Ctrl+R) to enter it.";
}
