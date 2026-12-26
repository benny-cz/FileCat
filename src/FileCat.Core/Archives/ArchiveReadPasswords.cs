using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Archives;

/// <summary>A password question, without retaining or displaying parser exception details.</summary>
public sealed class ArchiveReadPasswordRequiredException : IOException
{
    public ArchiveReadPasswordRequiredException() : this(ArchivesMsg.EnterPasswordToOpenArchiveText) { }
    private ArchiveReadPasswordRequiredException(LocalizedText text) : base(text.ToString()) => Fault.Attach(this, text);
}

/// <summary>What archive readers say about members a password protects.</summary>
public static class ArchiveReadPasswords
{
    /// <summary>A protected member of an archive whose password was not entered in this session.</summary>
    public static LocalizedText LockedMember => ArchivesMsg.LockedMemberText();
}
