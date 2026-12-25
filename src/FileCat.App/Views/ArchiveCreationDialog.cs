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
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.App.Messages;

namespace FileCat.App.Views;

/// <param name="Word">What the format is called in every language, such as "ZIP" or "TAR + gzip".</param>
internal sealed record ArchiveCreationFormat(ArchiveWriteFormat Format, [Technical] [property: Technical] string Word,
    [Technical] [property: Technical] string Extension, [Technical] [property: Technical] params string[] Aliases)
{
    internal static IReadOnlyList<ArchiveCreationFormat> All { get; } = [
        new(ArchiveWriteFormat.Zip, "ZIP", ".zip"), new(ArchiveWriteFormat.Tar, "TAR", ".tar"),
        new(ArchiveWriteFormat.TarGzip, "TAR + gzip", ".tar.gz", ".tgz"),
        new(ArchiveWriteFormat.TarBzip2, "TAR + bzip2", ".tar.bz2", ".tbz2", ".tbz"),
        new(ArchiveWriteFormat.TarZstd, "TAR + Zstandard", ".tar.zst", ".tzst"),
        new(ArchiveWriteFormat.SevenZip, "7z", ".7z"), new(ArchiveWriteFormat.Rar5, "RAR5", ".rar"),
        new(ArchiveWriteFormat.Cab, "CAB", ".cab"),
        // AW7: "Compress file". One regular file becomes one compressed stream named after it (report.txt.gz).
        new(ArchiveWriteFormat.Gzip, "gzip", ".gz"), new(ArchiveWriteFormat.Bzip2, "bzip2", ".bz2"),
        new(ArchiveWriteFormat.Zstd, "Zstandard", ".zst"),
    ];
    internal bool IsStandalone => ArchiveStandalone.IsStandalone(Format);
    /// <summary>The format's entry in the list, also where a sentence names it.</summary>
    internal LocalizedText Name => IsStandalone ? DialogsMsg.PackCompressOneFileText(Word) : LocalizedText.Of(MessageArg.Code(Word));
    /// <summary>The TAR format with the same compression, offered when a standalone format cannot hold the selection.</summary>
    [Technical]
    internal string TarAlternative => IsStandalone ? "TAR + " + Word : Word;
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
    IReadOnlyList<ArchiveCreationFormat> Formats, LocalizedText? Problem,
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
    private sealed record Choice<T>([property: DisplayText] string Name, T Value) { public override string ToString() => Name; }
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
    private LocalizedText? externalProblem;
    private LocalizedText? destinationReminder;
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
    internal ArchiveCreationDialog(string suggestedPath, LocalizedText selectedSummary, IReadOnlyList<ArchiveCreationFormat> formats,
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
        format = Box(DialogsMsg.PackFormatName, formats); format.SelectedIndex = 0;
        level = Box(DialogsMsg.PackLevelName, Array.Empty<object>());
        archiveMethod = Box(DialogsMsg.PackMethodName, Array.Empty<object>());
        cabMethod = Box(DialogsMsg.PackCabMethodName, new[] { Named("LZX", ArchiveCabMethod.Lzx),
            Named("MSZIP", ArchiveCabMethod.Mszip), new(DialogsMsg.PackStored, ArchiveCabMethod.Stored) });
        cabWindow = Box(DialogsMsg.PackCabWindowName, new[] { 21, 20, 19, 18, 17, 16, 15 }.Select(bits => Bytes(1 << bits, bits)).ToArray());
        string methodHelp = DialogsMsg.PackCabMethodHelp, windowHelp = DialogsMsg.PackCabWindowHelp(1 << 21);
        ToolTip.SetTip(cabMethod, methodHelp); AutomationProperties.SetHelpText(cabMethod, methodHelp);
        ToolTip.SetTip(cabWindow, windowHelp); AutomationProperties.SetHelpText(cabWindow, windowHelp);
        codec = Box(DialogsMsg.PackSevenZipMethodName, new[] {
            Named("LZMA2", ArchiveSevenZipCodec.Lzma2), Named("LZMA", ArchiveSevenZipCodec.Lzma),
            Named("PPMd", ArchiveSevenZipCodec.Ppmd7), Named("bzip2", ArchiveSevenZipCodec.Bzip2),
            Named("Deflate", ArchiveSevenZipCodec.Deflate), new(DialogsMsg.PackZstandard, ArchiveSevenZipCodec.Zstandard),
            new(DialogsMsg.PackStore, ArchiveSevenZipCodec.Copy),
        });
        filter = Box(DialogsMsg.PackPreprocessingName, new[] {
            new Choice<ArchiveSevenZipFilter>(DialogsMsg.PackNoFilter, ArchiveSevenZipFilter.None), Named("Delta", ArchiveSevenZipFilter.Delta),
            Named("x86", ArchiveSevenZipFilter.X86), Named("ARM", ArchiveSevenZipFilter.Arm), Named("ARM Thumb", ArchiveSevenZipFilter.ArmThumb),
            Named("ARM64", ArchiveSevenZipFilter.Arm64), Named("PowerPC", ArchiveSevenZipFilter.Ppc), Named("IA-64", ArchiveSevenZipFilter.Ia64),
            Named("SPARC", ArchiveSevenZipFilter.Sparc), Named("RISC-V", ArchiveSevenZipFilter.RiscV), new(DialogsMsg.PackSwapBytes(2), ArchiveSevenZipFilter.Swap2),
            new(DialogsMsg.PackSwapBytes(4), ArchiveSevenZipFilter.Swap4), Named("BCJ2 (x86)", ArchiveSevenZipFilter.Bcj2),
        });
        dictionary = Box(DialogsMsg.PackDictionaryName, new[] { 8 << 20, 1 << 20, 2 << 20, 4 << 20, 16 << 20 }.Select(bytes => Bytes(bytes, bytes)).ToArray());
        header = Box(DialogsMsg.PackHeaderName, new[] { Named("LZMA2", ArchiveSevenZipHeaderCompression.Lzma2),
            new(DialogsMsg.PackUncompressed, ArchiveSevenZipHeaderCompression.Raw) });
        protection = Box(DialogsMsg.PackProtectionName, new[] { new Choice<ArchiveEncryptionMode>(DialogsMsg.PackNoPassword, ArchiveEncryptionMode.None),
            new(DialogsMsg.PackProtectContents, ArchiveEncryptionMode.Data), new(DialogsMsg.PackProtectContentsAndNames, ArchiveEncryptionMode.DataAndNames) });
        password = new() { PasswordChar = '•', MinWidth = 240 }; confirmation = new() { PasswordChar = '•', MinWidth = 240 };
        delta = new() { Minimum = MinimumDelta, Maximum = MaximumDelta, Increment = 1, Value = 1, FormatString = "0", MinWidth = 100 };
        AutomationProperties.SetName(path, DialogsMsg.PackPathName); AutomationProperties.SetName(password, DialogsMsg.PackPasswordName);
        AutomationProperties.SetName(confirmation, DialogsMsg.PackConfirmPasswordName); AutomationProperties.SetName(delta, DialogsMsg.PackDeltaName);
        problem = Text("");
        AutomationProperties.SetAutomationId(problem, "Archive creation problem");
        // Formats this destination cannot take are left out of the list; this says why (only ZIP on Fedora's btrfs).
        formatsNote = Text(""); formatsNote.Classes.Add("muted"); formatsNote.IsVisible = false;
        AutomationProperties.SetAutomationId(formatsNote, "Formats not offered here");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        // Plan §11.2 step 6: checked source count and estimated extra space, or an honest unknown, before submission.
        estimate = Text(DialogsMsg.PackChecking); estimate.Classes.Add("muted");
        AutomationProperties.SetName(estimate, DialogsMsg.PackEstimateName);
        // The effective archive path wraps after its separators only (the text stays plain).
        preview = new Controls.PathTextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        fixedMethod = Text("");
        methodRow = Row(DialogsMsg.PackMethod, new Panel { Children = { archiveMethod, codec, fixedMethod } });
        levelRow = Row(DialogsMsg.PackLevel, level);
        cabMethodRow = Row(DialogsMsg.PackCabMethod, cabMethod);
        cabWindowRow = Row(DialogsMsg.PackCabWindow, cabWindow);
        cabHelp = Text(CabHelpText);
        protectionRow = Row(DialogsMsg.PackProtection, protection);
        confirmationRow = Row(DialogsMsg.PackConfirmPassword, confirmation);
        passwordHelp = Text(DialogsMsg.PackExistingPasswordHelp);
        protectionRows = new StackPanel { Spacing = 6, Children = { passwordHelp, Row(DialogsMsg.PackPassword, password), confirmationRow } };
        dictionaryRow = Row(DialogsMsg.PackDictionary, dictionary); deltaRow = Row(DialogsMsg.PackDelta, delta);
        advanced = new() { Header = DialogsMsg.PackSevenZipOptions, HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = { Row(DialogsMsg.PackPreprocessing, filter),
                dictionaryRow, deltaRow, Row(DialogsMsg.PackHeader, header) } } };
        var included = new Expander { Header = DialogsMsg.PackIncluded, Content = Text(DialogsMsg.PackIncludedHelp) };
        // Screen readers name an unnamed expander by its type ("Expander panel" in Orca); give each its header's words.
        AutomationProperties.SetName(advanced, DialogsMsg.PackSevenZipOptions); AutomationProperties.SetName(included, DialogsMsg.PackIncluded);
        // What is packed stands on a line of its own: a list of counts has no form that fits inside a sentence of every language.
        var destinationLabel = Text(Fmt.Lines(DialogsMsg.PackItemsText(selectedSummary), DialogsMsg.PackIntoText));
        Content = new() { Spacing = 8, Children = { destinationLabel, path,
            Row(DialogsMsg.PackFormat, format), formatsNote, methodRow, cabMethodRow, cabWindowRow, levelRow, cabHelp, advanced, protectionRow, protectionRows,
            preview, estimate, problem, included } };
        if (panels is { Count: > 0 })
            Content.Children.Insert(2, PanelDestinationChoices.Create(path, panels, ChoosePanel, FolderOf,
                target => destinationLabel.Text = Fmt.Lines(DialogsMsg.PackItemsText(selectedSummary), DialogsMsg.PackIntoTargetText(target))));
        if (inspectDestination is not null)
        {
            ConfirmPresentation = new(new(ArchivesMsg.Pack));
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

    private const int MinimumDelta = 1, MaximumDelta = 256;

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
            // l10n: technical (the names of compression methods; the other word is a message)
            fixedMethod.Text = selected.Format switch
            {
                ArchiveWriteFormat.Tar => DialogsMsg.PackUncompressed,
                ArchiveWriteFormat.TarGzip or ArchiveWriteFormat.Gzip => "gzip (Deflate)",
                ArchiveWriteFormat.TarBzip2 or ArchiveWriteFormat.Bzip2 => "bzip2",
                ArchiveWriteFormat.TarZstd or ArchiveWriteFormat.Zstd => "Zstandard",
                _ => "",
            };
            if (canStore)
            {
                archiveMethod.ItemsSource = new[] { selected.Format == ArchiveWriteFormat.Zip ? Named("Deflate", false) : new(DialogsMsg.PackRarCompression, false),
                    new(DialogsMsg.PackStore, true) };
                archiveMethod.SelectedIndex = 0;
            }
            level.ItemsSource = selected.Format switch
            {
                ArchiveWriteFormat.Zip => new[] { new Choice<int>(DialogsMsg.PackLevelNormal, 2), new(DialogsMsg.PackLevelFastest, 1) },
                ArchiveWriteFormat.Rar5 => new[] { new Choice<int>(DialogsMsg.PackLevelNormal, 3), new(DialogsMsg.PackLevelFastest, 1),
                    new(DialogsMsg.PackLevelFast, 2), new(DialogsMsg.PackLevelGood, 4), new(DialogsMsg.PackLevelBest, 5) },
                ArchiveWriteFormat.Cab => CabLevels(Value<ArchiveCabMethod>(cabMethod)),
                _ => new[] { new Choice<int>(DialogsMsg.PackLevelNormal, 2), new(DialogsMsg.PackLevelFast, 1), new(DialogsMsg.PackLevelSmaller, 3) },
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
        ArchiveCabMethod.Lzx => [new(DialogsMsg.PackLevelNormal, 2), new(DialogsMsg.PackLevelMuchSlower, 3)],
        ArchiveCabMethod.Mszip => [new(DialogsMsg.PackLevelNormal, 2), new(DialogsMsg.PackLevelFast, 1), new(DialogsMsg.PackLevelSmaller, 3)],
        ArchiveCabMethod.Stored => [new(DialogsMsg.PackStored, 0)],
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    };

    /// <summary>What a cabinet keeps of a file; the attributes that it records differ between the systems.</summary>
    [DisplayText]
    private static string CabHelpText => OperatingSystem.IsWindows() ? DialogsMsg.PackCabHelpWindows : DialogsMsg.PackCabHelpUnix;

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
        string? destination = null;
        LocalizedText? pathProblem = null;
        try { destination = ResolvePath(path.Text ?? "", selected); }
        catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException)
        {
            ClearDestinationObservation();
            pathProblem = ErrorText.ForPeople(failure);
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
        cabHelp.Text = ExistingTarget ? DialogsMsg.PackCabExistingHelp : CabHelpText;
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
        LocalizedText? error = externalProblem;
        LocalizedText? targetProblem = inspectDestination is null ? null : observation is { } current
            ? current.Problem : destinationReminder ?? DialogsMsg.PackCheckingDestinationText;
        try
        {
            if (selected.IsStandalone && singleFileName is null)
                throw Fault.New<ArgumentException>(DialogsMsg.PackOneFileOnlyText(selected.TarAlternative));
            int effort = hasLevels ? Value<int>(level) : 0;
            int distance = checked((int)(delta.Value ?? 1));
            if (seven && Value<ArchiveSevenZipFilter>(filter) == ArchiveSevenZipFilter.Delta && delta.Value != distance)
                throw Fault.New<ArgumentException>(DialogsMsg.PackDeltaRangeText(MinimumDelta, MaximumDelta));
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
                if (string.IsNullOrEmpty(password.Text)) throw Fault.New<ArgumentException>(DialogsMsg.PackPasswordMissingText);
                ArchiveJobPassword.ValidateEncoding(selected.Format, password.Text.AsSpan());
                if (!ExistingTarget && !string.Equals(password.Text, confirmation.Text, StringComparison.Ordinal)) throw Fault.New<ArgumentException>(DialogsMsg.PackPasswordsDifferText);
            }
            if (cab && estimateFacts is { } measured) ValidateCabEstimate(measured, cabCompression);
            if (inspectDestination is null && profile is not null && availability(new(destination, null, [], Profile: profile)) is { Available: false } refused)
                throw Fault.New<ArgumentException>(refused.Reason ?? ArchivesMsg.FormatUnavailableText);
            if (targetProblem is null && error is null) Selection = new(destination, selected, profile,
                effort switch { 0 => CompressionLevel.NoCompression, 1 => CompressionLevel.Fastest, _ => CompressionLevel.Optimal }, observation);
            if (inspectDestination is null) preview.Text = DialogsMsg.PackFilename(Path.GetFileName(destination));
        }
        catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException or OverflowException)
        { error = ErrorText.ForPeople(failure); preview.Text = ""; }
        if (inspectDestination is not null)
        {
            var shown = PathValue.Local(destination);
            preview.Text = ExistingTarget ? DialogsMsg.PackExistingPath(shown) : DialogsMsg.PackPath(shown);
        }
        UpdateReviewStatus(targetProblem ?? error ?? destinationReminder);
    }

    private void UpdateReviewStatus(LocalizedText? error)
    {
        problem.Text = error?.ToString() ?? "";
        AutomationProperties.SetName(problem, problem.Text);
        problem.IsVisible = error is not null;
        if (ConfirmPresentation is { } presentation)
            presentation.Update(ExistingTarget ? new(DialogContractsMsg.Continue, HelpText: DialogsMsg.PackReviewExisting) : new(ArchivesMsg.Pack));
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
        { result = new(null, null, false, ArchiveCreationFormat.All, ErrorText.ForPeople(error)); }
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
        { if (!cancellation.IsCancellationRequested) ShowEstimate(ArchivesMsg.SizeNotChecked); }
    }

    private void ValidateCabEstimate(PackEstimateResult measured, ArchiveCabMethod method)
    {
        if (measured.Files > CabFormat.MaxFiles)
            throw Fault.New<ArgumentException>(CabTexts.TooManyFiles(measured.Files));
        if (measured.LargestFile > CabFormat.MaxFolderBytes)
            throw Fault.New<ArgumentException>(CabTexts.FileTooLarge(measured.LargestFileName));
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
            throw Fault.New<ArgumentException>(CabTexts.WorstCaseTooLarge(measured.Bytes));
    }

    internal static string ResolvePath(string text, ArchiveCreationFormat format)
    {
        if (string.IsNullOrWhiteSpace(text)) throw Fault.New<ArgumentException>(DialogsMsg.PackChooseFilenameText);
        string full = Path.GetFullPath(PathUtil.ExpandUserInput(text.Trim()));
        if (Path.GetFileName(full).Length == 0) throw Fault.New<ArgumentException>(DialogsMsg.PackChooseFilenameText);
        string? known = KnownSuffix(full);
        // A compressed single file named like a TAR archive (notes.tar.gz) would be read back as an archive it is not.
        if (format.IsStandalone && known is not null && !format.Aliases.Prepend(format.Extension).Contains(known, StringComparer.OrdinalIgnoreCase))
        {
            var tar = ArchiveCreationFormat.All.First(item => item.Aliases.Prepend(item.Extension).Contains(known, StringComparer.OrdinalIgnoreCase));
            throw Fault.New<ArgumentException>(DialogsMsg.PackNamesOtherArchiveText(known, tar.Word, format.Extension));
        }
        if (format.Aliases.Prepend(format.Extension).Any(suffix => full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))) return full;
        string suffix = known ?? Path.GetExtension(full);
        if (suffix.Length != 0)
        {
            var typed = ArchiveCreationFormat.All.FirstOrDefault(item => item.Aliases.Prepend(item.Extension).Contains(suffix, StringComparer.OrdinalIgnoreCase));
            throw Fault.New<ArgumentException>(typed is null ? DialogsMsg.PackEndingMismatchText(suffix, format.Name)
                : DialogsMsg.PackEndingOfOtherText(suffix, format.Name, typed.Name));
        }
        return full + format.Extension;
    }
    private static string? KnownSuffix(string path) => ArchiveCreationFormat.All.SelectMany(item => item.Aliases.Prepend(item.Extension))
        .OrderByDescending(value => value.Length).FirstOrDefault(value => path.EndsWith(value, StringComparison.OrdinalIgnoreCase));
    internal ArchiveJobPassword? TakePassword()
    {
        if (Selection is null) throw Fault.New<InvalidOperationException>(DialogsMsg.PackCreationOptionsInvalidText);
        var selected = Selection; Selection = null;
        try { return selected.Profile?.Encryption.Mode is ArchiveEncryptionMode.Data or ArchiveEncryptionMode.DataAndNames ? new(password.Text.AsSpan()) : null; }
        finally { ClearSecrets(); }
    }
    internal ArchiveJobPassword? CopyPassword()
    {
        if (Selection is null) throw Fault.New<InvalidOperationException>(DialogsMsg.PackOptionsInvalidText);
        return Selection.Profile?.Encryption.Mode is ArchiveEncryptionMode.Data or ArchiveEncryptionMode.DataAndNames ? new(password.Text.AsSpan()) : null;
    }
    internal void CompleteTransfer() { Selection = null; ClearSecrets(); }
    internal void MarkExistingTarget() { ExistingTarget = true; externalProblem = null; Validate(); }
    internal void ShowProblem(LocalizedText message) { externalProblem = message; Validate(); }
    internal void Recheck(LocalizedText message)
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
    /// <summary>A choice whose name is the same in every language: a method, a processor.</summary>
    private static Choice<T> Named<T>([Technical] string word, T value) => new(word, value);
    /// <summary>A choice of a size in KiB or MiB.</summary>
    private static Choice<int> Bytes(int bytes, int value) => new(Fmt.Size(bytes, SizeStyle.BinaryWhole), value);
    private static ComboBox Box([DisplayText] string name, System.Collections.IEnumerable choices)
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
            .OfType<LocalizedText>().Distinct().ToArray();
        formatsNote.Text = reasons.Length == 0 ? "" : Fmt.Sentences([DialogsMsg.PackOtherFormatsText, .. reasons]);
        formatsNote.IsVisible = reasons.Length > 0;
    }

    private static TextBlock Text([DisplayText] string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
    [DisplayText]
    internal string EstimateText => estimate.Text ?? string.Empty;
    internal void SetEstimate(PackEstimateResult result)
    {
        estimateFacts = result;
        estimate.Text = result.Text;
        Validate();
    }
    internal void ShowEstimate([DisplayText] string text) => estimate.Text = text;
    private static Control Row([DisplayText] string label, Control control) => new WrapPanel { ItemSpacing = 8, LineSpacing = 4,
        Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, control } };
}
