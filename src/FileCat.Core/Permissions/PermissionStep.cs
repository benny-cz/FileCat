namespace FileCat.Core.Permissions;

/// <summary>A native step that a permissions reader or writer took, for the sentence that says it failed.</summary>
internal enum PermissionStep
{
    OpenOriginalEntry, OpenTreeEntry, OpenProcfsEntry, BindDirectoryEntry, ReadFileIdentity, ReadFileSystemIdentity,
    ReadInodeFlags, ReadProjectedMountIdentity, ReadHeldMountIdentity, DuplicateDescriptor,
    OpenDarwinDescriptor, OpenCapturedDirectory, OpenOriginalParent, ReadAclCapabilities, ReadDarwinEntry, ReadDarwinVolume,
}
