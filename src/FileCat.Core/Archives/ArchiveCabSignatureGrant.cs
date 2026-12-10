namespace FileCat.Core.Archives;

/// <summary>One job-local answer bound to the exact native cabinet and its assessed bytes.</summary>
internal sealed record ArchiveCabSignatureGrant(ArchiveFileObservation Original, string Revision);
