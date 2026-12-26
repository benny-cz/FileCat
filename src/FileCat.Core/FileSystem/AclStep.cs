namespace FileCat.Core.FileSystem;

/// <summary>The step of copying a file's or a folder's POSIX ACL that Linux refused.</summary>
internal enum AclStep
{
    SetFilePermissions,
    SetFolderPermissions,
    OpenFolder,
    ReadAcl,
    ReadWholeAcl,
    CopyAcl,
    ClearAcl,
}
