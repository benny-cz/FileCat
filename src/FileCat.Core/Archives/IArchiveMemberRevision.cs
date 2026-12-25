using FileCat.Core.Localization;

namespace FileCat.Core.Archives;

/// <summary>Listing revision evidence for member selection. It never replaces a complete native write assessment.</summary>
public interface IArchiveMemberRevision
{
    string? ArchiveRevision { get; }
    LocalizedText? ArchiveMutationProblem { get; }
}

/// <summary>Cheap opened-archive evidence carried by a shown member for later read-only admission.</summary>
public interface IArchiveSourceEvidence
{
    string? ArchiveSourceToken { get; }
    string? ArchiveSourceIdentity { get; }
}
