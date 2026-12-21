using System.IO.Compression;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;
using FileCat.Core.FileSystem;

namespace FileCat.App.Views;

internal sealed record ArchiveCreationFormat(ArchiveWriteFormat Format, string Name, string Extension, params string[] Aliases)
{
    internal static IReadOnlyList<ArchiveCreationFormat> All { get; } = [
        new(ArchiveWriteFormat.Zip, "ZIP", ".zip"), new(ArchiveWriteFormat.Tar, "TAR", ".tar"),
        new(ArchiveWriteFormat.TarGzip, "TAR + gzip", ".tar.gz", ".tgz"),
        new(ArchiveWriteFormat.TarBzip2, "TAR + bzip2", ".tar.bz2", ".tbz2", ".tbz"),
        new(ArchiveWriteFormat.TarZstd, "TAR + Zstandard", ".tar.zst", ".tzst"),
        new(ArchiveWriteFormat.SevenZip, "7z", ".7z"), new(ArchiveWriteFormat.Rar5, "RAR5", ".rar"),
        new(ArchiveWriteFormat.Cab, "CAB", ".cab"),
        // AW7: "Compress file". One regular file becomes one compressed stream named after it (report.txt.gz).
        new(ArchiveWriteFormat.Gzip, "gzip (compress one file)", ".gz"), new(ArchiveWriteFormat.Bzip2, "bzip2 (compress one file)", ".bz2"),
        new(ArchiveWriteFormat.Zstd, "Zstandard (compress one file)", ".zst"),
    ];
    internal bool IsStandalone => ArchiveStandalone.IsStandalone(Format);
    /// <summary>The TAR format with the same compression, offered when a standalone format cannot hold the selection.</summary>
    internal string TarAlternative => Format switch
    {
        ArchiveWriteFormat.Gzip => "TAR + gzip", ArchiveWriteFormat.Bzip2 => "TAR + bzip2", ArchiveWriteFormat.Zstd => "TAR + Zstandard", _ => Name,
    };
    internal ArchiveWriteProfile? DefaultProfile => Format switch
    {
        ArchiveWriteFormat.Zip => null,
        ArchiveWriteFormat.SevenZip => ArchiveWriteProfile.ForSevenZip(),
        ArchiveWriteFormat.Rar5 => ArchiveWriteProfile.ForRar5(),
        ArchiveWriteFormat.Cab => ArchiveWriteProfile.ForCab(ArchiveCabMethod.Lzx, 21, 2),
        _ => new(Format),
    };
    public override string ToString() => Name;
}

internal sealed record PackDestinationObservation(FileSystemItemInfo? Item, string? Identity, bool ZipWorker,
    IReadOnlyList<ArchiveCreationFormat> Formats, string? Problem,
    string? FolderIdentity = null, string? FolderFinalPath = null, ulong? FolderMountId = null)
{
    internal bool SameTarget(PackDestinationObservation other) => Item == other.Item && Identity == other.Identity &&
        ZipWorker == other.ZipWorker && FolderIdentity == other.FolderIdentity && FolderFinalPath == other.FolderFinalPath &&
        FolderMountId == other.FolderMountId;
}

internal sealed record ArchiveCreationSelection(string Path, ArchiveCreationFormat Format, ArchiveWriteProfile? Profile,
    CompressionLevel LegacyLevel, PackDestinationObservation? Destination = null);

/// <summary>Only public options survive this dialog. Password text is cleared on every exit or ownership transfer.</summary>
internal sealed class ArchiveCreationDialog : IDisposable
{
    private sealed record Choice<T>(string Name, T Value) { public override string ToString() => Name; }
    private readonly TextBox path, password, confirmation;
    private readonly ComboBox format, level, archiveMethod, codec, filter, dictionary, header, protection, cabMethod, cabWindow;
    private readonly NumericUpDown delta;
    private readonly Control methodRow, levelRow, protectionRow, protectionRows, confirmationRow, dictionaryRow, deltaRow,
        cabMethodRow, cabWindowRow;
    private readonly TextBlock fixedMethod, passwordHelp, cabHelp;
    private readonly Expander advanced;
    private readonly TextBlock problem, preview, estimate, formatsNote;
    private readonly Func<ArchivePlan, ArchiveJobAvailability> availability;
    // Whether a ZIP route is composed for a destination, whether or not its worker can run now (ZIP design, Interface).
    private readonly Func<ArchivePlan, bool> composes;
    private readonly Func<string, ArchiveCreationFormat, CancellationToken, Task<PackDestinationObservation>>? inspectDestination;
    private readonly Func<string, CancellationToken, Task<PackEstimateResult>>? measureDestination;
    private bool updating, generatedPath = true;
    private string generatedStem;
    private readonly string? singleFileName;
    private string? externalProblem;
    private string? destinationReminder;
    private PackEstimateResult? estimateFacts;
    private (string Path, ArchiveWriteFormat Format)? inspectedPath;
    private PackDestinationObservation? observation;
    private CancellationTokenSource? destinationStop;
    internal bool ExistingTarget { get; private set; }
    internal DialogButtonPresentation? ConfirmPresentation { get; }
    internal StackPanel Content { get; }
    internal Control InitialFocus => path;
    internal ArchiveCreationSelection? Selection { get; private set; }
    internal bool CanConfirm => Selection is not null && externalProblem is null;

    /// <param name="singleFileName">The name of the one selected regular file, or null when several items or a folder are packed;
    /// only then can a standalone compressed file be created.</param>
    internal ArchiveCreationDialog(string suggestedPath, string selectedSummary, IReadOnlyList<ArchiveCreationFormat> formats,
        Func<ArchivePlan, ArchiveJobAvailability> availability, string? singleFileName = null, Func<ArchivePlan, bool>? composes = null,
        IReadOnlyList<PanelDestination>? panels = null,
        Func<string, ArchiveCreationFormat, CancellationToken, Task<PackDestinationObservation>>? inspectDestination = null,
        Func<string, CancellationToken, Task<PackEstimateResult>>? measureDestination = null)
    {
        this.availability = availability; this.singleFileName = singleFileName;
        this.composes = composes ?? (plan => availability(plan).Available);
        this.inspectDestination = inspectDestination;
        this.measureDestination = measureDestination;
        string? known = KnownSuffix(suggestedPath);
        generatedStem = known is null ? suggestedPath : suggestedPath[..^known.Length];
        path = new() { Text = suggestedPath, MinWidth = 240 };
        format = Box("Archive format", formats); format.SelectedIndex = 0;
        level = Box("Compression level", Array.Empty<object>());
        archiveMethod = Box("Compression method", Array.Empty<object>());
        cabMethod = Box("CAB method", new[] { new Choice<ArchiveCabMethod>("LZX", ArchiveCabMethod.Lzx),
            new("MSZIP", ArchiveCabMethod.Mszip), new("Stored", ArchiveCabMethod.Stored) });
        cabWindow = Box("LZX window", new[] { new Choice<int>("2 MiB", 21), new("1 MiB", 20),
            new("512 KiB", 19), new("256 KiB", 18), new("128 KiB", 17), new("64 KiB", 16), new("32 KiB", 15) });
        const string methodHelp = "LZX favors size and takes longer. MSZIP is fast. Stored does not compress. Windows reads all three.";
        const string windowHelp = "A larger window finds repeats that lie further apart. 2 MiB is the largest a cabinet allows.";
        ToolTip.SetTip(cabMethod, methodHelp); AutomationProperties.SetHelpText(cabMethod, methodHelp);
        ToolTip.SetTip(cabWindow, windowHelp); AutomationProperties.SetHelpText(cabWindow, windowHelp);
        codec = Box("7z compression method", new[] {
            new Choice<ArchiveSevenZipCodec>("LZMA2", ArchiveSevenZipCodec.Lzma2), new("LZMA", ArchiveSevenZipCodec.Lzma),
            new("PPMd", ArchiveSevenZipCodec.Ppmd7), new("bzip2", ArchiveSevenZipCodec.Bzip2),
            new("Deflate", ArchiveSevenZipCodec.Deflate), new("Zstandard (compatible reader required)", ArchiveSevenZipCodec.Zstandard),
            new("Store (no compression)", ArchiveSevenZipCodec.Copy),
        });
        filter = Box("7z preprocessing", new[] {
            new Choice<ArchiveSevenZipFilter>("None", ArchiveSevenZipFilter.None), new("Delta", ArchiveSevenZipFilter.Delta),
            new("x86", ArchiveSevenZipFilter.X86), new("ARM", ArchiveSevenZipFilter.Arm), new("ARM Thumb", ArchiveSevenZipFilter.ArmThumb),
            new("ARM64", ArchiveSevenZipFilter.Arm64), new("PowerPC", ArchiveSevenZipFilter.Ppc), new("IA-64", ArchiveSevenZipFilter.Ia64),
            new("SPARC", ArchiveSevenZipFilter.Sparc), new("RISC-V", ArchiveSevenZipFilter.RiscV), new("Swap 2 bytes", ArchiveSevenZipFilter.Swap2),
            new("Swap 4 bytes", ArchiveSevenZipFilter.Swap4), new("BCJ2 (x86)", ArchiveSevenZipFilter.Bcj2),
        });
        dictionary = Box("7z dictionary", new[] { new Choice<int>("8 MiB", 8 << 20), new("1 MiB", 1 << 20),
            new("2 MiB", 2 << 20), new("4 MiB", 4 << 20), new("16 MiB", 16 << 20) });
        header = Box("7z header compression", new[] { new Choice<ArchiveSevenZipHeaderCompression>("LZMA2", ArchiveSevenZipHeaderCompression.Lzma2),
            new("Uncompressed", ArchiveSevenZipHeaderCompression.Raw) });
        protection = Box("Password protection", new[] { new Choice<ArchiveEncryptionMode>("No password", ArchiveEncryptionMode.None),
            new("Protect contents", ArchiveEncryptionMode.Data), new("Protect contents and names", ArchiveEncryptionMode.DataAndNames) });
        password = new() { PasswordChar = '•', MinWidth = 240 }; confirmation = new() { PasswordChar = '•', MinWidth = 240 };
        delta = new() { Minimum = 1, Maximum = 256, Increment = 1, Value = 1, FormatString = "0", MinWidth = 100 };
        AutomationProperties.SetName(path, "Archive path"); AutomationProperties.SetName(password, "Archive password");
        AutomationProperties.SetName(confirmation, "Confirm archive password"); AutomationProperties.SetName(delta, "Delta distance");
        problem = Text("");
        AutomationProperties.SetAutomationId(problem, "Archive creation problem");
        // Formats this destination cannot take are left out of the list; this says why (only ZIP on Fedora's btrfs).
        formatsNote = Text(""); formatsNote.Classes.Add("muted"); formatsNote.IsVisible = false;
        AutomationProperties.SetAutomationId(formatsNote, "Formats not offered here");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        // Plan §11.2 step 6: checked source count and estimated extra space, or an honest unknown, before submission.
        estimate = Text("Checking what will be packed…"); estimate.Classes.Add("muted");
        AutomationProperties.SetName(estimate, "Size and space estimate");
        // The effective archive path wraps after its separators only (the text stays plain).
        preview = new Controls.PathTextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        fixedMethod = Text("");
        methodRow = Row("Compression method", new Panel { Children = { archiveMethod, codec, fixedMethod } });
        levelRow = Row("Compression level", level);
        cabMethodRow = Row("CAB method:", cabMethod);
        cabWindowRow = Row("LZX window:", cabWindow);
        cabHelp = Text(OperatingSystem.IsWindows()
            ? "LZX favors size and takes longer; MSZIP is fast; Stored does not compress. FileCat records the files' read-only, hidden, system and archive attributes in the cabinet. Windows' own tools restore them; FileCat's extraction does not. Times are stored as local clock time in steps of two seconds. Folders without files are not stored."
            : "LZX favors size and takes longer; MSZIP is fast; Stored does not compress. A file without write permission is recorded as read-only. Times are stored as local clock time in steps of two seconds. Folders without files are not stored.");
        protectionRow = Row("Protection:", protection);
        confirmationRow = Row("Confirm password:", confirmation);
        passwordHelp = Text("Enter the existing archive's password, or leave it empty for an unprotected archive. Its protection mode is preserved.");
        protectionRows = new StackPanel { Spacing = 6, Children = { passwordHelp, Row("Password:", password), confirmationRow } };
        dictionaryRow = Row("Dictionary:", dictionary); deltaRow = Row("Delta distance:", delta);
        advanced = new() { Header = "7z options", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = { Row("Preprocessing:", filter),
                dictionaryRow, deltaRow, Row("Header compression:", header) } } };
        var included = new Expander { Header = "What is included", Content = Text(
            "Regular files and folders are checked before writing; links are not followed. Unsupported inputs are reviewed or refused. " +
            "An archive is not a complete backup of file permissions and security metadata. Creating it needs additional free disk space.") };
        // Screen readers name an unnamed expander by its type ("Expander panel" in Orca); give each its header's words.
        AutomationProperties.SetName(advanced, "7z options"); AutomationProperties.SetName(included, "What is included");
        var destinationLabel = Text("Pack " + selectedSummary + " into:");
        Content = new() { Spacing = 8, Children = { destinationLabel, path,
            Row("Format:", format), formatsNote, methodRow, cabMethodRow, cabWindowRow, levelRow, cabHelp, advanced, protectionRow, protectionRows,
            preview, estimate, problem, included } };
        if (panels is { Count: > 0 })
            Content.Children.Insert(2, PanelDestinationChoices.Create(path, panels, ChoosePanel, FolderOf,
                role => destinationLabel.Text = $"Pack {selectedSummary} into {role}:"));
        if (inspectDestination is not null)
        {
            ConfirmPresentation = new(new("Pack"));
            AutomationProperties.SetAutomationId(preview, "Effective archive destination");
            AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
        }
        // TextChanged is queued, so it cannot distinguish an automatic suffix change from an edit once
        // the updating scope has ended. Property changes are synchronous and keep that ownership exact.
        path.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            if (!updating)
            {
                generatedPath = false;
                destinationReminder = null;
                if (ExistingTarget) { ExistingTarget = false; ClearSecrets(); }
            }
            externalProblem = null; Validate();
        };
        password.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) { if (!updating) externalProblem = null; Validate(); } };
        confirmation.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) { if (!updating) externalProblem = null; Validate(); } };
        format.SelectionChanged += (_, _) => ChangeFormat();
        cabMethod.SelectionChanged += (_, _) => ChangeCabMethod();
        foreach (var box in new[] { level, archiveMethod, codec, filter, dictionary, header, protection }) box.SelectionChanged += (_, _) => Validate();
        cabWindow.SelectionChanged += (_, _) => Validate();
        delta.ValueChanged += (_, _) => Validate();
        ShowFormatsNote(formats, Path.GetDirectoryName(suggestedPath));
        ChangeFormat();
    }

    private static string? FolderOf(string value)
    {
        try { return value.Length > 0 ? Path.GetDirectoryName(Path.GetFullPath(PathUtil.ExpandUserInput(value))) : null; }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private void ChoosePanel(PanelDestination choice)
    {
        string file = Path.GetFileName(path.Text) ?? "";
        if (string.IsNullOrWhiteSpace(file)) file = Path.GetFileName(generatedStem) + ((ArchiveCreationFormat)format.SelectedItem!).Extension;
        generatedStem = Path.Combine(choice.Destination, Path.GetFileName(generatedStem));
        bool generated = generatedPath;
        path.Text = Path.Combine(choice.Destination, file);
        generatedPath = generated;
    }

    private void ChangeFormat()
    {
        if (updating || format.SelectedItem is not ArchiveCreationFormat selected) return;
        if (ExistingTarget) { ExistingTarget = false; ClearSecrets(); }
        updating = true;
        try
        {
            if (generatedPath)
            {
                // A compressed file keeps the whole file name (report.txt.gz); an archive uses the stem (report.zip).
                string stem = selected.IsStandalone && singleFileName is not null
                    ? Path.Combine(Path.GetDirectoryName(generatedStem) ?? "", singleFileName) : generatedStem;
                path.Text = stem + selected.Extension;
            }
            bool seven = selected.Format == ArchiveWriteFormat.SevenZip;
            bool canStore = selected.Format is ArchiveWriteFormat.Zip or ArchiveWriteFormat.Rar5;
            // A cabinet has its own method and window rows (UI_TEXT.md section 3).
            methodRow.IsVisible = selected.Format != ArchiveWriteFormat.Cab;
            archiveMethod.IsVisible = canStore;
            codec.IsVisible = advanced.IsVisible = seven;
            fixedMethod.IsVisible = !canStore && !seven;
            fixedMethod.Text = selected.Format switch
            {
                ArchiveWriteFormat.Tar => "Uncompressed",
                ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.Gzip => "gzip (Deflate)",
                ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.Bzip2 => "bzip2",
                ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Zstd => "Zstandard",
                _ => "",
            };
            if (canStore)
            {
                archiveMethod.ItemsSource = new[] { new Choice<bool>(selected.Format == ArchiveWriteFormat.Zip ? "Deflate" : "RAR5 compression", false),
                    new("Store (no compression)", true) };
                archiveMethod.SelectedIndex = 0;
            }
            level.ItemsSource = selected.Format switch
            {
                ArchiveWriteFormat.Zip => new[] { new Choice<int>("Normal", 2), new("Fastest", 1) },
                ArchiveWriteFormat.Rar5 => new[] { new Choice<int>("Normal", 3), new("Fastest", 1), new("Fast", 2), new("Good", 4), new("Best", 5) },
                ArchiveWriteFormat.Cab => CabLevels(Value<ArchiveCabMethod>(cabMethod)),
                _ => new[] { new Choice<int>("Normal", 2), new("Fast", 1), new("Smaller", 3) },
            };
            level.SelectedIndex = 0; externalProblem = null;
            if (selected.Format is not (ArchiveWriteFormat.Rar5 or ArchiveWriteFormat.SevenZip))
            { protection.SelectedIndex = 0; ClearSecrets(); }
        }
        finally { updating = false; }
        Validate();
    }

    private static Choice<int>[] CabLevels(ArchiveCabMethod method) => method switch
    {
        ArchiveCabMethod.Lzx => [new("Normal", 2), new("Smaller (much slower)", 3)],
        ArchiveCabMethod.Mszip => [new("Normal", 2), new("Fast", 1), new("Smaller", 3)],
        ArchiveCabMethod.Stored => [new("Stored", 0)],
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    };

    private void ChangeCabMethod()
    {
        if (updating || format.SelectedItem is not ArchiveCreationFormat { Format: ArchiveWriteFormat.Cab }) return;
        int oldLevel = level.SelectedItem is Choice<int> previous ? previous.Value : -1;
        updating = true;
        try
        {
            Choice<int>[] choices = CabLevels(Value<ArchiveCabMethod>(cabMethod));
            level.ItemsSource = choices;
            int kept = Array.FindIndex(choices, choice => choice.Value == oldLevel);
            level.SelectedIndex = kept < 0 ? 0 : kept;
        }
        finally { updating = false; }
        Validate();
    }

    private void Validate()
    {
        if (updating) return;
        Selection = null;
        if (format.SelectedItem is not ArchiveCreationFormat selected) return;
        string? destination = null, pathProblem = null;
        try { destination = ResolvePath(path.Text ?? "", selected); }
        catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException)
        {
            ClearDestinationObservation();
            pathProblem = failure.Message;
        }
        if (inspectDestination is not null && destination is not null && inspectedPath != (destination, selected.Format))
        {
            ClearDestinationObservation();
            inspectedPath = (destination, selected.Format);
            ExistingTarget = false;
            ClearSecrets();
            var stop = destinationStop = new CancellationTokenSource();
            _ = ObserveDestinationAsync(destination, selected, stop.Token);
        }
        bool seven = selected.Format == ArchiveWriteFormat.SevenZip, cab = selected.Format == ArchiveWriteFormat.Cab,
            encryptedFormat = seven || selected.Format == ArchiveWriteFormat.Rar5;
        var sevenCodec = seven ? Value<ArchiveSevenZipCodec>(codec) : ArchiveSevenZipCodec.Copy;
        ArchiveCabMethod cabCompression = Value<ArchiveCabMethod>(cabMethod);
        cabMethodRow.IsVisible = cab;
        cabWindowRow.IsVisible = cab && cabCompression == ArchiveCabMethod.Lzx;
        cabHelp.IsVisible = cab;
        cabHelp.Text = ExistingTarget
            ? "This cabinet exists. The files are added to it, compressed the way the cabinet already is; the method and level chosen here are not used."
            : OperatingSystem.IsWindows()
                ? "LZX favors size and takes longer; MSZIP is fast; Stored does not compress. FileCat records the files' read-only, hidden, system and archive attributes in the cabinet. Windows' own tools restore them; FileCat's extraction does not. Times are stored as local clock time in steps of two seconds. Folders without files are not stored."
                : "LZX favors size and takes longer; MSZIP is fast; Stored does not compress. A file without write permission is recorded as read-only. Times are stored as local clock time in steps of two seconds. Folders without files are not stored.";
        cabMethod.IsEnabled = cabWindow.IsEnabled = level.IsEnabled = !cab || !ExistingTarget;
        protectionRow.IsVisible = encryptedFormat && !ExistingTarget;
        bool hasLevels = selected.Format switch
        {
            ArchiveWriteFormat.Zip or ArchiveWriteFormat.Rar5 => !Value<bool>(archiveMethod),
            ArchiveWriteFormat.SevenZip => sevenCodec != ArchiveSevenZipCodec.Copy,
            ArchiveWriteFormat.Cab => cabCompression != ArchiveCabMethod.Stored,
            ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.Bzip2 => false,
            _ => true,
        };
        levelRow.IsVisible = hasLevels;
        bool usesDictionary = sevenCodec is ArchiveSevenZipCodec.Lzma or ArchiveSevenZipCodec.Lzma2;
        dictionaryRow.IsVisible = usesDictionary;
        deltaRow.IsVisible = seven && Value<ArchiveSevenZipFilter>(filter) == ArchiveSevenZipFilter.Delta;
        var mode = !encryptedFormat ? ArchiveEncryptionMode.None : ExistingTarget
            ? string.IsNullOrEmpty(password.Text) ? ArchiveEncryptionMode.None : ArchiveEncryptionMode.Data
            : Value<ArchiveEncryptionMode>(protection);
        if (!ExistingTarget && mode == ArchiveEncryptionMode.None) ClearSecrets();
        protectionRows.IsVisible = encryptedFormat && ExistingTarget || mode != ArchiveEncryptionMode.None;
        confirmationRow.IsVisible = !ExistingTarget; passwordHelp.IsVisible = ExistingTarget;
        if (destination is null)
        {
            UpdateReviewStatus(pathProblem);
            preview.Text = "";
            return;
        }
        string? error = externalProblem;
        string? targetProblem = inspectDestination is null ? null : observation is { } current
            ? current.Problem : destinationReminder ?? "Checking the archive destination…";
        try
        {
            if (selected.IsStandalone && singleFileName is null)
                throw new ArgumentException($"A compressed file holds exactly one file. To pack several items or a folder, choose {selected.TarAlternative}.");
            int effort = hasLevels ? Value<int>(level) : 0;
            int distance = checked((int)(delta.Value ?? 1));
            if (seven && Value<ArchiveSevenZipFilter>(filter) == ArchiveSevenZipFilter.Delta && delta.Value != distance)
                throw new ArgumentException("Delta distance must be a whole number from 1 to 256.");
            var encryption = mode == ArchiveEncryptionMode.None ? ArchiveEncryptionOptions.None : new ArchiveEncryptionOptions(mode);
            ArchiveWriteProfile? profile = selected.Format switch
            {
                // ZIP takes the worker profile where a ZIP route is composed for this destination (refused below with the
                // worker's reason when it cannot run here), and its existing route elsewhere. The worker's levels: 0 normal
                // Deflate, 1 fastest, 3 stored.
                ArchiveWriteFormat.Zip => new ArchiveWriteProfile(ArchiveWriteFormat.Zip, compressionLevel: effort switch { 0 => 3, 1 => 1, _ => 0 }) is var zip &&
                    (inspectDestination is null ? composes(new(destination, null, [], Profile: zip)) : observation?.ZipWorker == true) ? zip : null,
                ArchiveWriteFormat.Rar5 => ArchiveWriteProfile.ForRar5((ArchiveRar5Compression)effort, encryption),
                ArchiveWriteFormat.Cab => ExistingTarget ? ArchiveWriteProfile.ForCab(ArchiveCabMethod.Preserve, level: 3)
                    : ArchiveWriteProfile.ForCab(cabCompression, cabCompression == ArchiveCabMethod.Lzx ? Value<int>(cabWindow) : 0, effort),
                ArchiveWriteFormat.SevenZip => ArchiveWriteProfile.ForSevenZip(new(sevenCodec, Value<ArchiveSevenZipFilter>(filter),
                    deltaDistance: Value<ArchiveSevenZipFilter>(filter) == ArchiveSevenZipFilter.Delta ? distance : 1,
                    headerCompression: Value<ArchiveSevenZipHeaderCompression>(header)),
                    effort, usesDictionary ? Value<int>(dictionary) : 8 << 20, encryption),
                ArchiveWriteFormat.Tar or ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.Bzip2 => new(selected.Format),
                _ => new(selected.Format, compressionLevel: effort),
            };
            if (mode != ArchiveEncryptionMode.None)
            {
                if (string.IsNullOrEmpty(password.Text)) throw new ArgumentException("Enter a password or choose No password.");
                ArchiveJobPassword.ValidateEncoding(selected.Format, password.Text.AsSpan());
                if (!ExistingTarget && !string.Equals(password.Text, confirmation.Text, StringComparison.Ordinal)) throw new ArgumentException("The passwords do not match.");
            }
            if (cab && estimateFacts is { } measured) ValidateCabEstimate(measured, cabCompression);
            if (inspectDestination is null && profile is not null && availability(new(destination, null, [], Profile: profile)) is { Available: false } refused)
                throw new ArgumentException(refused.Reason ?? "Writing this format is unavailable here. Choose another format or location.");
            if (targetProblem is null && error is null) Selection = new(destination, selected, profile,
                effort switch { 0 => CompressionLevel.NoCompression, 1 => CompressionLevel.Fastest, _ => CompressionLevel.Optimal }, observation);
            if (inspectDestination is null) preview.Text = "Filename: " + Path.GetFileName(destination);
        }
        catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException or OverflowException)
        { error = failure.Message; preview.Text = ""; }
        if (inspectDestination is not null)
            preview.Text = $"{(ExistingTarget ? "Existing archive" : "Archive path")}: {Formatters.SafeName(destination)}";
        UpdateReviewStatus(targetProblem ?? error ?? destinationReminder);
    }

    private void UpdateReviewStatus(string? error)
    {
        problem.Text = error ?? "";
        AutomationProperties.SetName(problem, problem.Text);
        problem.IsVisible = error is not null;
        if (ConfirmPresentation is { } presentation)
            presentation.Update(ExistingTarget ? new("Continue", HelpText: "Review the existing archive.") : new("Pack"));
    }

    private void ClearDestinationObservation()
    {
        if (inspectDestination is null) return;
        destinationStop?.Cancel();
        destinationStop?.Dispose();
        destinationStop = null;
        inspectedPath = null;
        observation = null;
        estimateFacts = null;
        estimate.Text = "";
    }

    private async Task ObserveDestinationAsync(string destination, ArchiveCreationFormat selected, CancellationToken cancellation)
    {
        PackDestinationObservation result;
        try { result = await inspectDestination!(destination, selected, cancellation); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        { result = new(null, null, false, ArchiveCreationFormat.All, Formatters.SafeName(error.Message)); }
        if (cancellation.IsCancellationRequested) return;
        observation = result;
        ExistingTarget = result.Item is { IsDirectory: false };
        updating = true;
        try
        {
            // A refused selection stays selected and explains the reason. Changing folders never chooses a different writer.
            format.ItemsSource = result.Formats.Contains(selected) ? result.Formats : result.Formats.Append(selected).ToArray();
            format.SelectedItem = selected;
        }
        finally { updating = false; }
        ShowFormatsNote(result.Formats, Path.GetDirectoryName(destination));
        Validate();
        if (result.Problem is not null || measureDestination is null) return;
        try
        {
            var measured = await measureDestination(Path.GetDirectoryName(destination)!, cancellation);
            if (!cancellation.IsCancellationRequested) SetEstimate(measured);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        { if (!cancellation.IsCancellationRequested) ShowEstimate("The size of the selection could not be checked."); }
    }

    private void ValidateCabEstimate(PackEstimateResult measured, ArchiveCabMethod method)
    {
        if (measured.Files > CabFormat.MaxFiles)
            throw new ArgumentException(CabTexts.TooManyFiles(measured.Files));
        if (measured.LargestFile > CabFormat.MaxFolderBytes)
            throw new ArgumentException(CabTexts.FileTooLarge(measured.LargestFileName));
        if (ExistingTarget) return;
        decimal blocks = decimal.Ceiling((decimal)measured.Bytes / CabFormat.FrameBytes);
        int payload = method switch
        {
            ArchiveCabMethod.Stored => CabFormat.MaxStoredBlock,
            ArchiveCabMethod.Mszip => CabFormat.FrameBytes + 7,
            ArchiveCabMethod.Lzx => 36864,
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
        decimal bound = CabFormat.HeaderBytes + CabFormat.FolderEntryBytes +
            measured.Files * (CabFormat.FileEntryBytes + 2m) + blocks * (CabFormat.DataHeaderBytes + payload);
        if (measured.Bytes > CabFormat.MaxFolderBytes || bound > CabFormat.MaxCabinetBytes)
            throw new ArgumentException(CabTexts.WorstCaseTooLarge(measured.Bytes));
    }

    internal static string ResolvePath(string text, ArchiveCreationFormat format)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Choose an archive filename.");
        string full = Path.GetFullPath(PathUtil.ExpandUserInput(text.Trim()));
        if (Path.GetFileName(full).Length == 0) throw new ArgumentException("Choose an archive filename.");
        string? known = KnownSuffix(full);
        // A compressed single file named like a TAR archive (notes.tar.gz) would be read back as an archive it is not.
        if (format.IsStandalone && known is not null && !format.Aliases.Prepend(format.Extension).Contains(known, StringComparer.OrdinalIgnoreCase))
        {
            var tar = ArchiveCreationFormat.All.First(item => item.Aliases.Prepend(item.Extension).Contains(known, StringComparer.OrdinalIgnoreCase));
            throw new ArgumentException($"The name ends in {known}, which names a {tar.Name} archive. Choose {tar.Name}, or give the compressed file a name ending in {format.Extension}.");
        }
        if (format.Aliases.Prepend(format.Extension).Any(suffix => full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) return full;
        string suffix = known ?? Path.GetExtension(full);
        if (suffix.Length != 0)
        {
            var typed = ArchiveCreationFormat.All.FirstOrDefault(item => item.Aliases.Prepend(item.Extension).Contains(suffix, StringComparer.OrdinalIgnoreCase));
            throw new ArgumentException($"The name ends in {suffix}, but the selected format is {format.Name}. " +
                (typed is null ? "Change the extension." : $"Change the extension or choose {typed.Name}."));
        }
        return full + format.Extension;
    }
    private static string? KnownSuffix(string path) => ArchiveCreationFormat.All.SelectMany(item => item.Aliases.Prepend(item.Extension))
        .OrderByDescending(value => value.Length).FirstOrDefault(value => path.EndsWith(value, StringComparison.OrdinalIgnoreCase));
    internal ArchiveJobPassword? TakePassword()
    {
        if (Selection is null) throw new InvalidOperationException("Archive creation options are invalid.");
        var selected = Selection; Selection = null;
        try { return selected.Profile?.Encryption.Mode is ArchiveEncryptionMode.Data or ArchiveEncryptionMode.DataAndNames ? new(password.Text.AsSpan()) : null; }
        finally { ClearSecrets(); }
    }
    internal ArchiveJobPassword? CopyPassword()
    {
        if (Selection is null) throw new InvalidOperationException("Archive options are invalid.");
        return Selection.Profile?.Encryption.Mode is ArchiveEncryptionMode.Data or ArchiveEncryptionMode.DataAndNames ? new(password.Text.AsSpan()) : null;
    }
    internal void CompleteTransfer() { Selection = null; ClearSecrets(); }
    internal void MarkExistingTarget() { ExistingTarget = true; externalProblem = null; Validate(); }
    internal void ShowProblem(string message) { externalProblem = message; Validate(); }
    internal void Recheck(string message)
    {
        destinationReminder = message;
        ClearDestinationObservation();
        Validate();
    }
    private void ClearSecrets()
    {
        bool previous = updating; updating = true;
        try { password.Text = ""; confirmation.Text = ""; }
        finally { updating = previous; }
    }
    public void Dispose() { ClearDestinationObservation(); ClearSecrets(); }
    private static T Value<T>(ComboBox box) => ((Choice<T>)box.SelectedItem!).Value;
    private static ComboBox Box(string name, System.Collections.IEnumerable choices)
    { var box = new ComboBox { ItemsSource = choices, SelectedIndex = 0, MinWidth = 210 }; AutomationProperties.SetName(box, name); return box; }
    // Left-aligned: a stretched block narrower than the dialog (its long path box) would otherwise be centered.
    /// <summary>Why the formats left out of the list cannot be written into <paramref name="folder"/>, in their own words.</summary>
    private void ShowFormatsNote(IEnumerable<ArchiveCreationFormat> offered, string? folder)
    {
        var reasons = string.IsNullOrEmpty(folder) ? [] : ArchiveCreationFormat.All.Except(offered)
            .Where(item => item.DefaultProfile is not null)
            .Select(item => availability(new(Path.Combine(folder, ".filecat-format-check" + item.Extension), null, [],
                Profile: item.DefaultProfile)))
            // No writer for the format on this system (Linux ARM64): its refusal ends "The archive was not changed",
            // which a note shown before anything is written must not say.
            .Select(state => ReferenceEquals(state, ArchiveJobAvailability.Unqualified)
                ? ArchiveWriteRoutes.Reason(ArchiveWriteRouteRefusal.RuntimeNotQualified) : state.Reason)
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        formatsNote.Text = reasons.Length == 0 ? "" : "Other formats are not offered here. " + string.Join(" ", reasons);
        formatsNote.IsVisible = reasons.Length > 0;
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
    internal string EstimateText => estimate.Text ?? string.Empty;
    internal void SetEstimate(PackEstimateResult result)
    {
        estimateFacts = result;
        estimate.Text = result.Text;
        Validate();
    }
    internal void ShowEstimate(string text) => estimate.Text = text;
    private static Control Row(string label, Control control) => new WrapPanel { ItemSpacing = 8, LineSpacing = 4,
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, control } };
}
