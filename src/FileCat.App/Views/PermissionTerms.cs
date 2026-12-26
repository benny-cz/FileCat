namespace FileCat.App.Views;

/// <summary>Which files and folders an access rule reaches.</summary>
internal enum RuleReach
{
    ThisFile, ThisFolder, NoTargets, NothingOnFile, FolderSubfoldersAndFiles, FolderAndSubfolders, FolderAndFiles,
    SubfoldersAndFiles, Subfolders, Files
}

/// <summary>What a rule or a class of Unix permissions allows. The values are the three permission bits.</summary>
internal enum UnixRights { NoRights, Execute, Write, WriteExecute, Read, ReadExecute, ReadWrite, ReadWriteExecute }

/// <summary>One of the three Unix permissions.</summary>
internal enum UnixRight { Read, Write, Execute }

/// <summary>Whose Unix permissions a check box changes. With an access control list, the group's place is the limit of its class.</summary>
internal enum ModeClass { Owner, Group, GroupLimit, Others }

/// <summary>Whether an item takes over rules from its parent folder, and whether its rules are stored without the marks that say so.</summary>
internal enum InheritanceState { Enabled, Protected, EnabledLegacy, ProtectedLegacy }

/// <summary>Whether a sentence is about a file or a folder.</summary>
internal enum InspectedItem { File, Folder }
