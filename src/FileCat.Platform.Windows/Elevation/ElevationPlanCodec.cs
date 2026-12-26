using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FileCat.Core.Jobs;
using FileCat.Core.Records;
using FileCat.Core.Analysis;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows.Analysis;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Recovery;

namespace FileCat.Platform.Windows.Elevation;

/// <summary>
/// The plan's wire format: strict JSON, a SHA-256 the requester passes to the broker, and validation of everything
/// the broker will act on. The plan file sits in a user-writable folder, so its content is untrusted input.
/// </summary>
/// <summary>Which path of a step a problem is about; the texts about it are chosen by it.</summary>
internal enum PlanPath { Item, Source, DestinationFolder, ParentFolder }

public static partial class ElevationPlanCodec
{
    public const int MaxPlanBytes = 32 * 1024 * 1024;
    public const int MaxSteps = 10_000;
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    /// <summary>A token of the plan's format, in every language: the helper has a headline of its own for people.</summary>
    [Technical]
    internal const string MetadataTitle = "Read whole-volume NTFS metadata";
    [Technical]
    internal const string MetadataFields = "NameUtf16,ObjectId,ParentId,Attributes";

    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 16,
    };

    public static byte[] Serialize(ElevationPlan plan) => JsonSerializer.SerializeToUtf8Bytes(plan, Options);

    /// <summary>
    /// The reader takes no report above its limit. The words of the steps in the helper's language go before that happens; the
    /// outcome and the English of every step stay.
    /// </summary>
    public static byte[] SerializeResult(ElevationResult result)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, Options);
        return bytes.Length <= MaxPlanBytes ? bytes
            : JsonSerializer.SerializeToUtf8Bytes(result with { Steps = [.. result.Steps.Select(step => step with { MessageText = null })] }, Options);
    }

    public static ElevationPlan Parse(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxPlanBytes) throw Fault.New<InvalidDataException>(ElevationMsg.PlanTooLargeText);
        try
        {
            var plan = JsonSerializer.Deserialize<ElevationPlan>(json, Options) ?? throw Fault.New<InvalidDataException>(ElevationMsg.PlanEmptyText);
            bool fileSecurity = IsFileSecurityPlan(plan);
            if (fileSecurity && json.Length > MaxFileSecurityPlanBytes)
                throw Fault.New<InvalidDataException>(ElevationMsg.SecurityPlanTooLargeText);
            if (fileSecurity && !json.SequenceEqual(Serialize(plan)))
                throw Fault.New<InvalidDataException>(ElevationMsg.SecurityPlanFormatText);
            if (!fileSecurity && plan.Steps?.Any(step => step?.Verb == ElevatedVerb.EnumerateNtfsMetadata) == true &&
                !json.SequenceEqual(Serialize(plan)))
                throw Fault.New<InvalidDataException>(ElevationMsg.MetadataPlanFormatText);
            return plan;
        }
        catch (JsonException ex) { throw Fault.New<InvalidDataException>(ElevationMsg.PlanNotValidText(ex.Message), ex); }
    }

    public static ElevationResult ParseResult(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxPlanBytes) throw Fault.New<InvalidDataException>(ElevationMsg.ResultTooLargeText);
        try { return JsonSerializer.Deserialize<ElevationResult>(json, Options) ?? throw Fault.New<InvalidDataException>(ElevationMsg.ResultEmptyText); }
        catch (JsonException ex) { throw Fault.New<InvalidDataException>(ElevationMsg.ResultNotValidText(ex.Message), ex); }
    }

    /// <summary>
    /// A report describes an ordered prefix of this plan, or an unchanged refusal. Check the whole report before
    /// counting any step: duplicate/missing indices must never turn an unreported operation into a completed one.
    /// This checks consistency, not authentication of the user-writable exchange.
    /// </summary>
    internal static bool IsValidResult(ElevationResult result, ElevationPlan plan)
    {
        if (result.Nonce != plan.Nonce || result.Steps is null || result.Steps.Count > plan.Steps.Count) return false;
        if (!Enum.IsDefined(result.Kind) || result.Kind == RefusalKind.Refused != result.Refused is not null) return false;
        if (!result.Consented) return !result.Finished && !result.Stopped && result.Steps.Count == 0;
        if (result.Kind != RefusalKind.None || (result.Finished || result.Stopped) && result.Steps.Count != plan.Steps.Count) return false;
        for (int i = 0; i < result.Steps.Count; i++)
        {
            var step = result.Steps[i];
            if (step is null || step.Index != i || !Enum.IsDefined(step.Outcome) || step.Message is null ||
                step.ItemsDone < 0 || step.ItemsFailed < 0) return false;
        }
        return true;
    }

    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <summary>Every problem that makes the plan unacceptable; empty when the broker may display it.</summary>
    public static IReadOnlyList<LocalizedText> Validate(ElevationPlan plan, DateTime nowUtc)
    {
        if (IsFileSecurityPlan(plan)) return ValidateFileSecurityPlan(plan, nowUtc);
        var problems = new List<LocalizedText>();
        if (plan.Version != ElevationPlan.CurrentVersion) problems.Add(ElevationMsg.PlanVersionUnsupportedText(plan.Version));
        if (plan.Steps is not { Count: > 0 and <= MaxSteps } || plan.Steps.Any(step => step is null))
            return [ElevationMsg.PlanStepCountText(MaxSteps)];
        bool metadata = plan.Steps.Any(step => step.Verb == ElevatedVerb.EnumerateNtfsMetadata);
        if (metadata ? !NtfsMetadataProtocol.ValidNonce(plan.Nonce) : plan.Nonce is not { Length: 32 } || !plan.Nonce.All(Uri.IsHexDigit))
            problems.Add(ElevationMsg.PlanHasNoIdentifierText);
        TimeSpan allowedLead = metadata ? TimeSpan.Zero : TimeSpan.FromMinutes(2);
        if (plan.CreatedUtc.Kind != DateTimeKind.Utc || plan.CreatedUtc < nowUtc - MaxAge || plan.CreatedUtc > nowUtc + allowedLead)
            problems.Add(ElevationMsg.PlanTooOldText);
        try { _ = new SecurityIdentifier(plan.UserSid); }
        catch (ArgumentException) { problems.Add(ElevationMsg.PlanHasNoUserText); }
        if (plan.Title is not { Length: > 0 and <= 300 }) problems.Add(ElevationMsg.PlanHasNoTitleText);
        if (metadata && (plan.Title != MetadataTitle || plan.UserName != "" || plan.RequesterProcessId <= 0))
            problems.Add(ElevationMsg.MetadataPlanFieldsInvalidText);
        for (int i = 0; i < plan.Steps.Count && problems.Count < 20; i++)
            if (StepProblem(plan.Steps[i]) is { } problem) problems.Add(ElevationMsg.StepProblemText(i + 1, problem));
        if (plan.Steps.Count > 1 && (metadata || plan.Steps.Any(s => s.Verb == ElevatedVerb.ReadDevice)))
            problems.Add(ElevationMsg.ReadSessionAloneText);
        return problems;
    }

    private static readonly System.Text.RegularExpressions.Regex DevicePath =
        new(@"^(\\\\\?\\Volume\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}|\\\\\.\\PhysicalDrive[0-9]{1,3})$");

    private static readonly System.Text.RegularExpressions.Regex SessionName = new("^FileCat-read-[0-9A-F]{32}$");

    private static LocalizedText? StepProblem(ElevatedStep s)
    {
        LocalizedText? PathProblem(string? path, PlanPath what)
        {
            if (path is null) return ElevationMsg.StepPathMissingText(what);
            try { SecureFileOps.Split(path); }
            catch (ArgumentException ex) { return ElevationMsg.StepPathRefusedText(what, ErrorText.ForPeople(ex)); }
            return null;
        }
        if (s.Verb == ElevatedVerb.EnumerateNtfsMetadata) return MetadataStepProblem(s);
        if (s.NtfsMetadata is not null) return ElevationMsg.StepNeedsMetadataVerbText;
        bool fileVerb = s.Verb != ElevatedVerb.Registry;
        if (!fileVerb && (s.Path ?? s.Destination ?? s.Name) is not null || fileVerb && s.Registry is not null)
            return ElevationMsg.StepMixesFieldsText;
        switch (s.Verb)
        {
            case ElevatedVerb.Registry:
                return s.Registry is null ? ElevationMsg.StepRegistryMissingText : RegistryProblem(s.Registry);
            case ElevatedVerb.DeleteTree:
                return PathProblem(s.Path, PlanPath.Item) ?? (SecureFileOps.Split(s.Path!).Parts.Length == 0 ? ElevationMsg.StepDeletesVolumeText : null);
            case ElevatedVerb.CopyTree:
            case ElevatedVerb.MoveItem:
                return PathProblem(s.Path, PlanPath.Source) ?? PathProblem(s.Destination, PlanPath.DestinationFolder) ?? NameProblem(s.Name)
                       ?? (SecureFileOps.Split(s.Path!).Parts.Length == 0 ? ElevationMsg.StepMovesVolumeText : null)
                       ?? (s.Verb == ElevatedVerb.MoveItem && !ElevationPaths.SameVolume(s.Path!, s.Destination!) ? ElevationMsg.StepMovesBetweenVolumesText : null);
            case ElevatedVerb.Rename:
                return PathProblem(s.Path, PlanPath.Item) ?? NameProblem(s.Name) ?? (SecureFileOps.Split(s.Path!).Parts.Length == 0 ? ElevationMsg.StepRenamesVolumeText : null);
            case ElevatedVerb.CreateDirectory:
                return PathProblem(s.Destination, PlanPath.ParentFolder) ?? NameProblem(s.Name);
            case ElevatedVerb.ReadDevice:
                if (s.Path is null || !(DevicePath.IsMatch(s.Path) || DeviceTopology.IsDiskInterfacePath(s.Path)))
                    return ElevationMsg.StepDeviceFormText;
                if (s.Name is null || !SessionName.IsMatch(s.Name)) return ElevationMsg.StepSessionNameInvalidText;
                return s.Destination is not null || s.ReplaceExisting || s.SetAttributes != 0 || s.ClearAttributes != 0
                    ? ElevationMsg.StepSessionFieldsText : null;
            case ElevatedVerb.SetAttributes:
                const FileAttributes editable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System |
                                                FileAttributes.Archive | FileAttributes.NotContentIndexed;
                if ((s.SetAttributes & ~editable) != 0 || (s.ClearAttributes & ~editable) != 0 || (s.SetAttributes & s.ClearAttributes) != 0)
                    return ElevationMsg.StepAttributesRefusedText;
                return PathProblem(s.Path, PlanPath.Item);
            default:
                return ElevationMsg.StepUnknownText;
        }
    }

    internal static LocalizedText? MetadataStepProblem(ElevatedStep step)
    {
        if (step is not { Verb: ElevatedVerb.EnumerateNtfsMetadata, NtfsMetadata: { } scope } ||
            step.Path is not null || step.Name is not null || step.Destination is not null || step.Registry is not null ||
            step.FileSecurity is not null || step.ReplaceExisting || step.SetAttributes != 0 || step.ClearAttributes != 0)
            return ElevationMsg.MetadataStepFieldsText;
        if (NtfsMetadataVolume.CanonicalGuid(scope.Volume) is not { } canonical || canonical != scope.Volume)
            return ElevationMsg.MetadataStepVolumeText;
        if (!NonzeroHex(scope.VolumeSerial, 16) || !NonzeroHex(scope.RootFileId, 32) ||
            !NonzeroHex(scope.RequesterImageId, 48) || scope.RequesterCreatedFileTime <= 0 ||
            !ValidLogonText(scope.RequesterLogonSid))
            return ElevationMsg.MetadataStepEvidenceText;
        if (scope.ProtocolVersion != NtfsMetadataProtocol.Version || scope.MaximumRecords != AnalysisLimits.Observations ||
            scope.Fields != MetadataFields)
            return ElevationMsg.MetadataStepProtocolText;
        return null;
    }

    private static bool NonzeroHex(string? value, int length) =>
        value is not null && value.Length == length && value.Any(c => c != '0') &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool ValidLogonText(string? value) =>
        value is { Length: >= 11 and <= 30 } && value.StartsWith("S-1-5-5-", StringComparison.Ordinal) &&
        value[8..].Split('-') is [var high, var low] && uint.TryParse(high, out uint a) && uint.TryParse(low, out uint b) &&
        value == FormattableString.Invariant($"S-1-5-5-{a}-{b}");

    private static LocalizedText? NameProblem(string? name) =>
        name is null || name.Length is 0 or > 255 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(':')
            ? ElevationMsg.StepNameInvalidText : null;

    private static LocalizedText? RegistryProblem(ElevatedRegistryChange r)
    {
        static bool KeyOk(string path)
        {
            // HKCU is resolved to HKU\<SID> before elevation: the broker's own HKCU may belong to another account.
            var parts = path.Split('\\');
            return parts[0] is "HKLM" or "HKU" && parts.Skip(1).All(p => p.Length > 0 && p is not ("." or "..")) &&
                   !(parts[0] == "HKU" && parts.Length < 2);
        }
        if (!KeyOk(r.KeyPath)) return ElevationMsg.StepRegistryKeyText;
        if (r.TargetKeyPath is { } target && !KeyOk(target)) return ElevationMsg.StepRegistryTargetText;
        if (r.View is not ("default" or "32" or "64")) return ElevationMsg.StepRegistryViewText;
        try { _ = ToChange(r); }
        catch (FormatException) { return ElevationMsg.StepRegistryBase64Text; }
        bool needsExpected = r.Action is RegistryAction.DeleteValue or RegistryAction.CopyValue or RegistryAction.RenameValue;
        bool needsDesired = r.Action == RegistryAction.SetValue;
        bool needsTarget = r.Action is RegistryAction.CopyValue or RegistryAction.RenameValue or RegistryAction.CopyKey;
        bool needsDigest = r.Action is RegistryAction.DeleteKey or RegistryAction.CopyKey;
        if (needsExpected && r.ExpectedData is null) return ElevationMsg.StepRegistryNoExpectedText;
        if (needsDesired && r.DesiredData is null) return ElevationMsg.StepRegistryNoValueText;
        if (needsTarget && (r.TargetKeyPath is null || r.TargetName is null)) return ElevationMsg.StepRegistryNoDestinationText;
        if (r.Action == RegistryAction.RenameKey && r.TargetName is null) return ElevationMsg.StepRegistryNoKeyNameText;
        if (needsDigest && r.TreeDigest is null) return ElevationMsg.StepRegistryNoScopeText;
        if ((r.ExpectedData?.Length ?? 0) + (r.DesiredData?.Length ?? 0) > RegistryRaw.EditLimit * 3L) return ElevationMsg.StepRegistryTooLargeText;
        return null;
    }

    public static ElevatedRegistryChange FromChange(RegistryChange change, string userSid)
    {
        [return: Technical]
        string Map(Location key)
        {
            if (key.Path == "HKCU") return @"HKU\" + userSid;
            if (key.Path.StartsWith(@"HKCU\", StringComparison.Ordinal)) return @"HKU\" + userSid + key.Path[4..];
            if (RegistryAliases.IsAliasPath(key.Path)) throw Fault.New<NotSupportedException>(RegistryAliases.ReadOnlyReason);
            return key.Path;
        }
        // l10n: technical (the name of the standard Registry view in a plan)
        return new ElevatedRegistryChange(change.Action, Map(change.Key), change.Key.Session ?? "default", change.Name,
            change.Expected?.Type, change.Expected is null ? null : Convert.ToBase64String(change.Expected.Data),
            change.Desired?.Type, change.Desired is null ? null : Convert.ToBase64String(change.Desired.Data),
            change.TargetKey is null ? null : Map(change.TargetKey), change.TargetName, change.TreeDigest);
    }

    public static RegistryChange ToChange(ElevatedRegistryChange r)
    {
        var key = new Location(Schemes.Registry, r.KeyPath, session: r.View);
        return new RegistryChange(r.Action, key, r.Name,
            r.ExpectedData is null ? null : new RegistryValueSnapshot(r.ExpectedType ?? 0, Convert.FromBase64String(r.ExpectedData)),
            r.DesiredData is null ? null : new RegistryValueSnapshot(r.DesiredType ?? 0, Convert.FromBase64String(r.DesiredData)),
            r.TargetKeyPath is null ? null : new Location(Schemes.Registry, r.TargetKeyPath, session: r.View), r.TargetName, r.TreeDigest);
    }

    /// <summary>
    /// One step in words, as the consent window and reports show it, with drive-letter paths resolved by the calling process (the
    /// broker, when it displays). Every value of the plan stands in a placeholder, which escapes what could end the line or
    /// change its order, and none is shortened: the step is what a person approves. <paramref name="requesterSid"/> is the plan's
    /// requesting user: a Registry hive under HKU is called theirs only when it is (release issue I17).
    /// </summary>
    public static LocalizedText Describe(ElevatedStep s, string? requesterSid)
    {
        static LocalizedText P(string? volumePath) =>
            ElevationConsent.Whole(PathValue.Local(volumePath is null ? "?" : ElevationPaths.ToDisplayPath(volumePath)));
        return s.Verb switch
        {
            ElevatedVerb.Registry => RegistryText(s.Registry!, requesterSid),
            ElevatedVerb.DeleteTree => ElevationMsg.DeleteStepText(P(s.Path)),
            ElevatedVerb.CopyTree => s.ReplaceExisting ? ElevationMsg.CopyStepReplacingText(P(s.Path), P(s.Destination), s.Name ?? "")
                : ElevationMsg.CopyStepKeepingText(P(s.Path), P(s.Destination), s.Name ?? ""),
            ElevatedVerb.MoveItem => ElevationMsg.MoveStepText(P(s.Path), P(s.Destination), s.Name ?? ""),
            ElevatedVerb.Rename => ElevationMsg.RenameStepText(P(s.Path), s.Name ?? ""),
            ElevatedVerb.CreateDirectory => ElevationMsg.CreateFolderStepText(s.Name ?? "", P(s.Destination)),
            ElevatedVerb.SetAttributes => (RecordText.AttributeNames(s.SetAttributes), RecordText.AttributeNames(s.ClearAttributes)) switch
            {
                ({ } set, { } clear) => ElevationMsg.AttributesStepText(P(s.Path), set, clear),
                ({ } set, null) => ElevationMsg.AttributesStepSetText(P(s.Path), set),
                (null, { } clear) => ElevationMsg.AttributesStepClearText(P(s.Path), clear),
                _ => ElevationMsg.AttributesStepNoneText(P(s.Path)),
            },
            ElevatedVerb.ReadDevice => ReadDeviceText(s.Path),
            ElevatedVerb.EnumerateNtfsMetadata => ReadMetadataText(s.NtfsMetadata!.Volume.TrimEnd('\\')),
            _ => LocalizedText.Of(MessageArg.Code(s.Verb.ToString())),
        };
    }

    /// <summary>A step that reads "physical disk 1", "drive E: (\\?\Volume{…})" or what else the path names.</summary>
    private static LocalizedText ReadDeviceText(string? path)
    {
        // l10n: technical (how Windows names a disk by its number)
        const string disk = @"\\.\PhysicalDrive";
        if (path is not null && path.StartsWith(disk, StringComparison.OrdinalIgnoreCase)) return ElevationMsg.ReadDiskStepText(path[disk.Length..]);
        if (path is not null && DeviceTopology.IsDiskInterfacePath(path)) return ElevationMsg.ReadSelectedDiskStepText(PathValue.Local(path));
        return DriveOf(path) is { } drive ? ElevationMsg.ReadDriveStepText(PathValue.Local(drive), PathValue.Local(path!))
            : ElevationMsg.ReadVolumeStepText(PathValue.Local(path ?? "?"));
    }

    private static LocalizedText ReadMetadataText(string volume) => DriveOf(volume) is { } drive
        ? ElevationMsg.ReadDriveMetadataStepText(PathValue.Local(drive), PathValue.Local(volume))
        : ElevationMsg.ReadVolumeMetadataStepText(PathValue.Local(volume));

    /// <summary>The drive letter, or the folder, at which a volume is found; null when it has none.</summary>
    private static string? DriveOf(string? volume)
    {
        if (volume is null) return null;
        string shown = ElevationPaths.ToDisplayPath(volume + "\\");
        return shown.StartsWith(@"\\?\", StringComparison.Ordinal) ? null : shown.TrimEnd('\\');
    }

    private static LocalizedText RegistryText(ElevatedRegistryChange r, string? requesterSid)
    {
        var change = ToChange(r);
        var text = RegistryChangeRunner.Describe(change);
        if (change.Desired is { } desired)
            text = ElevationMsg.RegistryStepWithValueText(text, RegistryValueCodec.TypeName(desired.Type),
                RegistryRaw.Preview(new RegistryValueData(desired.Type, desired.Data, desired.Data.Length), escaped: true));
        var hives = new[] { r.KeyPath, r.TargetKeyPath }.OfType<string>().Select(HiveOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
        LocalizedText[] owners = [.. hives.Select(h => HiveOwner(h, requesterSid))];
        return owners.Length > 0 ? ElevationMsg.StepWithOwnersText(text, Fmt.Clauses(owners)) : text;
    }

    /// <summary>The hive under HKU a key path names ("S-1-5-21-…", "S-1-5-21-…_Classes", ".DEFAULT"), or null.</summary>
    private static string? HiveOf(string keyPath)
    {
        var parts = keyPath.Split('\\');
        return parts.Length >= 2 && parts[0].Equals("HKU", StringComparison.OrdinalIgnoreCase) ? parts[1] : null;
    }

    /// <summary>Whose Registry an HKU hive is, in words: the requesting user's only when its SID is theirs.</summary>
    private static LocalizedText HiveOwner(string hive, string? requesterSid)
    {
        // l10n: technical (the end of a hive's name)
        const string classes = "_Classes";
        string sid = hive.EndsWith(classes, StringComparison.OrdinalIgnoreCase) ? hive[..^classes.Length] : hive;
        if (requesterSid is null)
            return hive.Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) ? ElevationMsg.HiveOfDefaultProfileText(DefaultProfile)
                : sid.StartsWith("S-", StringComparison.OrdinalIgnoreCase) ? ElevationMsg.HiveOfAccountText(DisplayName(sid), sid)
                : ElevationMsg.HiveOtherText(Users(hive));
        if (sid.Equals(requesterSid, StringComparison.OrdinalIgnoreCase)) return ElevationMsg.HiveOfRequesterText;
        return hive.Equals(".DEFAULT", StringComparison.OrdinalIgnoreCase) ? ElevationMsg.HiveOfDefaultProfileNotRequesterText(DefaultProfile)
            : sid.StartsWith("S-", StringComparison.OrdinalIgnoreCase) ? ElevationMsg.HiveOfAccountNotRequesterText(DisplayName(sid), sid)
            : ElevationMsg.HiveOtherNotRequesterText(Users(hive));
    }

    // l10n: technical (a path in the Registry)
    private static LocalizedText Users(string hive) => ElevationConsent.Whole(new PathValue(@"HKU\" + hive, PathSyntax.Windows));

    [Technical]
    private const string DefaultProfile = @"HKU\.DEFAULT";

    public static string DisplayName(string sid)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return sid; }
    }

    internal static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
