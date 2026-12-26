using System.Text.Json;

namespace FileCat.Terminal.Tests;

/// <summary>
/// A page of the terminal application and how a person gets there from the two panels: the file the cursor is put on, then
/// the keys. Keys stand between spaces; <c>type:</c> and <c>paste:</c> are followed by the characters, in which
/// <c>{registry}</c> is the address of the scenario's own Registry key, and <c>wait</c> lets the job end that the keys before it
/// started. The page is a member of the session's enumeration of page kinds.
/// </summary>
internal sealed record TerminalScenario(string Name, string Page, string Cursor = "", string Keys = "")
{
    /// <summary>The only system that has the page, as <see cref="TerminalScenarios.System"/> names it; empty for all three.</summary>
    internal string OnlyOn { get; init; } = "";

    /// <summary>The page kind on Linux and macOS, where it is another than on Windows.</summary>
    internal string? OnUnix { get; init; }

    /// <summary>The page kind in an elevated or root process, to which FileCat refuses the page itself with a message.</summary>
    internal string? WhenPrivileged { get; init; }

    /// <summary>The page kind on Linux ARM64, where FileCat refuses the page itself with a message (<see cref="LinuxX64Lanes"/>).</summary>
    internal string? OnLinuxArm64 { get; init; }

    /// <summary>What the session's key file says, or null for a session without one.</summary>
    internal string? KeyFile { get; init; }

    /// <summary>What the session's command file says, or null for a session without one.</summary>
    internal string? CommandFile { get; init; }

    /// <summary>The session finds the record of a copy that was interrupted in the middle of a file.</summary>
    internal bool HasInterruptedCopy { get; init; }

    /// <summary>The page needs the process that writes archives, which filecat-tui itself is in an installation.</summary>
    internal bool HasArchiveWorker { get; init; }

    /// <summary>Writes what the page needs beyond the two sample folders, before the session starts.</summary>
    internal Action<TerminalScenarioPlaces>? Prepare { get; init; }

    internal bool IsApplicable => OnlyOn.Length == 0 || OnlyOn == TerminalScenarios.System;

    internal string PageHere => (Environment.IsPrivilegedProcess ? WhenPrivileged : null) ?? (LinuxX64Lanes.Qualified ? null : OnLinuxArm64) ??
        (OperatingSystem.IsWindows() ? null : OnUnix) ?? Page;
}

/// <summary>
/// The scenarios that a frame run captures (docs/design/localization/TESTS.md §9). A name is part of the file names of a run
/// and must stay as it is, so that two runs can be compared.
/// </summary>
internal static class TerminalScenarios
{
    internal const string Windows = "Windows";
    internal const string Linux = "Linux";
    internal const string MacOS = "macOS";

    internal static string System => OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsLinux() ? Linux : MacOS;

    internal static IReadOnlyList<TerminalScenario> All { get; } =
    [
        new("panels", "Panels", "alpha01.txt"),
        new("panels-folder", "Panels", "dir01"),
        new("panels-long-name", "Panels", "a-very-long"),
        new("panels-marked", "Panels", "alpha01.txt", "Insert Insert"),
        // The counts that choose each plural form a language can have.
        new("counts-0", "Panels", "alpha01.txt"),
        new("counts-1", "Panels", "alpha01.txt", "Insert"),
        new("counts-2", "Panels", "alpha01.txt", "Insert Insert"),
        new("counts-3", "Panels", "alpha01.txt", "Insert Insert Insert"),
        new("counts-4", "Panels", "alpha01.txt", "Insert Insert Insert Insert"),
        new("counts-6", "Panels", "alpha01.txt", "Insert Insert Insert Insert Insert Insert"),
        new("panels-long-listing", "Panels", "alpha01.txt", "Alt+T"),
        new("panels-brief-listing", "Panels", "alpha01.txt", "Alt+T Alt+T"),
        new("panels-quick-view", "Panels", "alpha01.txt", "Q"),
        new("panels-quit-pending", "Panels", "alpha01.txt", "Ctrl+Q"),
        new("panels-unmark-message", "Panels", "alpha01.txt", "U"),
        new("help", "Help", Keys: "F1"),
        new("help-page2", "Help", Keys: "F1 PageDown PageDown PageDown"),
        new("help-search", "Help", Keys: "F1 type:/"),
        new("actions", "Actions", "alpha01.txt", "C"),
        new("delete-review", "DeleteReview", "alpha01.txt", "F8"),
        new("delete-permanent-review", "DeleteReview", "alpha01.txt", "Shift+F8"),
        new("copy-review", "Review", "alpha01.txt", "F5"),
        new("copy-review-marked", "Review", "alpha01.txt", "Insert Insert Insert F5"),
        new("move-review", "Review", "bravo02.md", "F6"),
        new("rename", "Review", "bravo02.md", "F2"),
        new("create-folder", "CreateItem", Keys: "F7"),
        new("create-file", "CreateItem", Keys: "T"),
        new("viewer", "Viewer", "alpha01.txt", "F3"),
        new("viewer-search", "ViewerSearch", "alpha01.txt", "F3 type:/"),
        new("viewer-go-to", "ViewerGoTo", "alpha01.txt", "F3 type::"),
        new("hex-view", "Viewer", "data04.bin", "Alt+F3"),
        new("quick-view-binary", "Panels", "data04.bin", "Q"),
        new("file-diff-binary", "FileDiff", "data04.bin", "I"),
        new("hex-edit", "HexEdit", "data04.bin", "X"),
        new("search-form", "SearchForm", Keys: "F"),
        new("search-results", "SearchResults", Keys: "F Enter"),
        new("compare-form", "CompareForm", Keys: "type:="),
        new("compare-run", "Panels", Keys: "type:= Enter"),
        new("file-diff", "FileDiff", "alpha01.txt", "I"),
        new("disk-usage", "DiskUsage", Keys: "D") { WhenPrivileged = "Panels" },
        new("properties", "Properties", "alpha01.txt", "A"),
        new("properties-folder", "Properties", "dir01", "A"),
        new("permissions", "PermissionInspect", "alpha01.txt", "A M") { OnUnix = "PermissionModeEdit" },
        new("theme", "ThemePicker", Keys: "F1 T"),
        new("language", "Language", Keys: "C action:Terminal.Language.Language"),
        new("key-capture", "KeyCapture", Keys: "F1 K"),
        new("command-line", "CommandLine", Keys: "type:;"),
        new("archive-panel", "Panels", "echo05.zip", "Enter"),
        new("archive-extract-review", "ExtractReview", "echo05.zip", "Enter Down F5"),
        new("archive-as-file-copy", "Review", "echo05.zip", "F5"),
        new("unpack-review", "Panels", "echo05.zip", "Alt+F9"),
        new("pack-review", "PackReview", "alpha01.txt", "Alt+F5"),
        new("registry-panel", "Panels", Keys: "Ctrl+L Ctrl+U paste:reg: Enter") { OnlyOn = Windows },
        new("registry-evidence", "RegistryEvidence", Keys: "Ctrl+L Ctrl+U paste:reg: Enter Home A") { OnlyOn = Windows },
        new("sort", "Sort", Keys: "O"),
        new("filter", "Filter", Keys: "type:/"),
        new("location", "Location", Keys: "Ctrl+L"),
        new("mark-mask", "MarkMask", Keys: "type:+"),
        new("panel-find", "PanelFind", Keys: "S"),
        new("quit", "Panels", Keys: "F10"),
        new("operations", "Operations", Keys: "F12"),
        new("hotlist", "Hotlist", Keys: "type:'"),
        new("working-sets", "WorkingSets", Keys: "W"),
        new("retained-edits", "Panels", Keys: "E") { OnUnix = "RetainedEdits" },
        new("hex-recovery", "HexRecoveryList", Keys: "Y"),
        new("undo", "Panels", Keys: "Ctrl+Z"),
        new("checksums", "Checksums", "alpha01.txt", "H"),
        new("link-review", "LinkReview", "alpha01.txt", "Alt+F6"),
        new("bulk-rename", "BulkRename", "alpha01.txt", "Insert Insert M"),
        new("hidden-data", "HiddenData", "alpha01.txt", "A H"),
        new("operation-detail", "OperationDetail", "notes07.txt", "F5 F8 F12 D"),
        new("operations-decision", "Operations", "alpha01.txt", "F5 F8 F12"),
        new("decision", "Decision", "alpha01.txt", "F5 F8 F12 Enter"),
        new("quit-with-work", "Quit", "alpha01.txt", "F5 F8 F10"),
        new("interrupted", "Interrupted", Keys: "F12 I"),
        new("interrupted-copy", "Interrupted", Keys: "F12 I") { HasInterruptedCopy = true },
        new("interrupted-cleanup", "CleanupConfirm", Keys: "F12 I C") { HasInterruptedCopy = true, OnlyOn = Linux, WhenPrivileged = "Interrupted", OnLinuxArm64 = "Interrupted" },
        new("command-review", "CommandLine", "alpha01.txt", "type:! type:echo1 Enter"),
        new("opener-review", "OpenerReview", "alpha01.txt", "Enter") { CommandFile = OpenerForText },
        new("command-line-open", "Panels", "alpha01.txt") { CommandFile = CommandLineAlwaysOpen },
        new("command-line-open-typed", "Panels", "alpha01.txt", "type:echo1") { CommandFile = CommandLineAlwaysOpen },
        new("command-line-open-actions", "Actions", "alpha01.txt", "type::") { CommandFile = CommandLineAlwaysOpen },
        new("command-line-open-help", "Help", Keys: "F1") { CommandFile = CommandLineAlwaysOpen },
        new("vi-keys-help", "Help", Keys: "F1") { KeyFile = ViKeys },
        new("vi-keys-actions", "Actions", "alpha01.txt", "type::") { KeyFile = ViKeys },
        new("help-operations", "Help", Keys: "F12 F1"),
        new("help-viewer", "Help", "alpha01.txt", "F3 F1"),
        new("help-review", "Help", "alpha01.txt", "F5 F1"),
        new("help-end", "Help", Keys: "F1 End"),
        new("page-actions", "Actions", "alpha01.txt", "F5 Ctrl+G"),
        new("viewer-actions", "Actions", "alpha01.txt", "F3 Ctrl+G"),
        new("viewer-wrapped", "Viewer", "alpha01.txt", "F3 W End"),
        new("location-refused", "Panels", Keys: "Ctrl+L Ctrl+U paste:nowhere: Enter"),
        new("hex-value", "HexValue", "data04.bin", "X E"),
        new("hex-value-review", "HexValueReview", "data04.bin", "X E type:ff Enter"),
        new("hex-edit-staged", "HexEdit", "data04.bin", "X E type:ff Enter Enter"),
        new("hex-go-to", "HexGoTo", "data04.bin", "X G"),
        new("hex-save-review", "HexSaveReview", "data04.bin", "X E type:ff Enter Enter S"),
        new("hex-save-as", "HexSaveAs", "data04.bin", "X E type:ff Enter Enter A"),
        new("hex-save-as-review", "HexSaveAsReview", "data04.bin", "X E type:ff Enter Enter A Enter"),
        new("hex-exit-review", "HexExitReview", "data04.bin", "X E type:ff Enter Enter Escape"),
        new("hex-interrupted", "HexInterrupted", "data04.bin", "X") { Prepare = TerminalScenarioSamples.InterruptedHexSave },
        new("hex-interrupted-finish", "HexInterrupted", "data04.bin", "X F") { Prepare = TerminalScenarioSamples.InterruptedHexSave },
        new("hex-recovery-list", "HexRecoveryList", Keys: "Y") { Prepare = TerminalScenarioSamples.InterruptedHexSave },
        new("hex-recovery-detail", "HexRecoveryDetail", Keys: "Y Enter") { Prepare = TerminalScenarioSamples.InterruptedHexSave },
        new("hex-recovery-rollback", "HexRecoveryDetail", Keys: "Y Enter B") { Prepare = TerminalScenarioSamples.InterruptedHexSave },
        new("undo-review", "UndoReview", "bravo02.md", "F6 F8 wait Ctrl+Z"),
        new("sync-review", "SyncReview", Keys: "type:= Down Down Down Space Enter"),
        new("full-names", "FullNames", "alpha01.txt", "Insert Insert Shift+F8 F3"),
        new("archive-password", "ArchivePassword", "locked10.7z", "Enter") { Prepare = TerminalScenarioSamples.LockedArchive },
        new("archive-folder", "ArchiveFolder", "echo05.zip", "Enter F7"),
        new("archive-rename", "ArchiveFolder", "echo05.zip", "Enter End F2") { OnlyOn = Linux, HasArchiveWorker = true },
        new("archive-delete", "ArchiveDelete", "echo05.zip", "Enter End F8"),
        new("archive-edit", "ArchiveEdit", "echo05.zip", "Enter End F4") { OnlyOn = Linux, HasArchiveWorker = true },
        new("archive-add", "ArchiveAdd", "echo05.zip", "Enter Tab End F5"),
        new("archive-recovery", "ArchiveRecovery", Keys: "F12 I C") { OnlyOn = Linux, Prepare = TerminalScenarioSamples.InterruptedArchive },
        new("archive-interrupted", "Interrupted", Keys: "F12 I") { OnlyOn = Linux, Prepare = TerminalScenarioSamples.InterruptedArchive },
        new("image-panel", "Panels", "image09.img", "R wait:recovery") { Prepare = TerminalScenarioSamples.DiskImage },
        new("image-evidence", "RecoveryEvidence", "image09.img", "R wait:recovery End Enter") { Prepare = TerminalScenarioSamples.DiskImage },
        new("image-volumes", "Panels", "disk12.img", "R wait:recovery") { Prepare = TerminalScenarioSamples.PartitionedImage },
        new("image-volume-evidence", "RecoveryEvidence", "disk12.img", "R wait:recovery End A") { Prepare = TerminalScenarioSamples.PartitionedImage },
        new("image-search", "RecoverySearch", "image09.img", "R wait:recovery G") { Prepare = TerminalScenarioSamples.DiskImage },
        new("image-recover-review", "ExtractReview", "image09.img", "R wait:recovery End F5") { Prepare = TerminalScenarioSamples.DiskImage },
        new("disk-usage-export", "DiskUsageExportPath", Keys: "D E") { WhenPrivileged = "Panels" },
        new("disk-usage-export-review", "DiskUsageExportReview", Keys: "D E Enter") { WhenPrivileged = "Panels" },
        new("disk-usage-folder", "DiskUsage", Keys: "D Down Enter") { WhenPrivileged = "Panels" },
        new("disk-usage-types", "DiskUsage", Keys: "D P P N") { WhenPrivileged = "Panels" },
        new("disk-usage-ages", "DiskUsage", Keys: "D P P P") { WhenPrivileged = "Panels" },
        new("disk-usage-problems", "DiskUsage", Keys: "D I") { WhenPrivileged = "Panels" },
        new("registry-key", "Panels", Keys: RegistryKey) { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-value-evidence", "RegistryEvidence", Keys: RegistryKey + "End A") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-create", "RegistryCreateForm", Keys: RegistryKey + "F7") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-create-review", "RegistryCreateReview", Keys: RegistryKey + "F7 type:key05 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-new-value", "RegistryNewValueName", Keys: RegistryKey + "T") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-new-value-data", "RegistryNewValueData", Keys: RegistryKey + "T type:d04 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-new-value-review", "RegistryNewValueReview", Keys: RegistryKey + "T type:d04 Enter type:4444 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-edit-value", "RegistryEditValueData", Keys: RegistryKey + "Down F4") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-edit-number", "RegistryEditValueData", Keys: RegistryKey + "Down Down F4") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-edit-list", "RegistryEditValueData", Keys: RegistryKey + "End F4") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-edit-value-review", "RegistryEditValueReview", Keys: RegistryKey + "Down F4 type:4444 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-rename-value", "RegistryRenameValueName", Keys: RegistryKey + "End F2") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-rename-value-review", "RegistryRenameValueReview", Keys: RegistryKey + "End F2 type:5 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-rename-key", "RegistryRenameKeyName", Keys: RegistryKey + "F2") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-rename-key-review", "RegistryRenameKeyReview", Keys: RegistryKey + "F2 type:5 Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-delete-value", "RegistryDeleteValueReview", Keys: RegistryKey + "End F8") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-delete-key", "RegistryDeleteKeyReview", Keys: RegistryKey + "F8") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-copy-value", "RegistryCopyValueReview", Keys: RegistryTarget + RegistryKey + "End F5") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("registry-copy-key", "RegistryCopyKeyReview", Keys: RegistryTarget + RegistryKey + "F5") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.RegistryKeys },
        new("permissions-add-rule", "PermissionGrantForm", "alpha01.txt", "A M G") { OnlyOn = Windows },
        new("permissions-add-rule-review", "PermissionGrantReview", "alpha01.txt", "A M G Ctrl+U paste:S-1-5-32-546 Enter") { OnlyOn = Windows },
        new("permissions-remove-rule", "PermissionGrantForm", "alpha01.txt", "A M U") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.ExplicitRule },
        new("permissions-remove-rule-review", "PermissionGrantReview", "alpha01.txt", "A M U Down Enter") { OnlyOn = Windows, Prepare = TerminalScenarioSamples.ExplicitRule },
        new("permission-mode-review", "PermissionModeReview", "alpha01.txt", "A M type:640 Enter") { OnlyOn = Linux, OnLinuxArm64 = "PermissionModeEdit" },
        new("acl", "PosixAclInspect", "alpha01.txt", "A L") { OnlyOn = Linux, Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-folder", "PosixAclInspect", "dir01", "A L") { OnlyOn = Linux, Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-add-rule", "PosixAclGrantForm", "alpha01.txt", "A L N") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-add-rule-review", "PosixAclGrantReview", "alpha01.txt", "A L N type:23457 Enter") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-default-rule", "PosixAclGrantForm", "dir01", "A L D") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-default-rule-review", "PosixAclGrantReview", "dir01", "A L D type:23457 Enter") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-remove-rule", "PosixAclGrantForm", "alpha01.txt", "A L U") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("acl-remove-defaults", "PosixAclGrantReview", "dir01", "A L X") { OnlyOn = Linux, OnLinuxArm64 = "PosixAclInspect", Prepare = TerminalScenarioSamples.NamedAccessRules },
        new("mac-acl", "DarwinAclInspect", "alpha01.txt", "A L") { OnlyOn = MacOS },
    ];

    /// <summary>The panel shows the scenario's own Registry key, its cursor on the key in it.</summary>
    private const string RegistryKey = @"Ctrl+L Ctrl+U paste:{registry}\src Enter Home Down ";

    /// <summary>The other panel shows the empty key beside it.</summary>
    private const string RegistryTarget = @"Tab Ctrl+L Ctrl+U paste:{registry}\dst Enter Tab ";

    private const string CommandLineAlwaysOpen = """{ "commandLineAlwaysOpen": true }""";

    private const string ViKeys = """{ "navigation": "vi" }""";

    /// <summary>A program that every system has and that FileCat trusts; the scenario only reviews it.</summary>
    private static string OpenerForText => $$"""
        { "enterToOpen": true, "openers": [{ "extension": ".txt", "program": {{JsonSerializer.Serialize(
            OperatingSystem.IsWindows() ? Path.Join(Environment.SystemDirectory, "where.exe") : "/bin/cat")}}, "arguments": [] }] }
        """;
}
