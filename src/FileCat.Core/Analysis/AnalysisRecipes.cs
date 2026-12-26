using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Analysis;

public enum AnalysisMetadataRecipe
{
    LargestFiles, OldLargeFiles, DownloadsInstallers, GeneratedBuildOutput, ApplicationCache, CustomFilter, GrowthSinceAnalysis,
    AllocationDifference, ManySmallFiles, UnmeasuredLocations, LargeExtraData, LargestFolders
}

public sealed record AnalysisRecipeDefinition(AnalysisMetadataRecipe Recipe, [Technical] string Id, int Version, LocalizedText Title,
    LocalizedText Rule, LocalizedText Limitations);

public sealed record AnalysisRecipeRequest(AnalysisMetadataRecipe Recipe, ImmutableArray<string> RootIds,
    UInt128? MinimumBytes = null, int? MinimumAgeDays = null);

public enum AnalysisRecipeMatch { OutsideScope, Excluded, NoMatch, Unknown, Candidate }

public readonly record struct AnalysisRecipeFinding(AnalysisRecipeMatch Match, LocalizedText? Evidence = null,
    ulong? ContextPath = null, ulong? MarkerPath = null, ulong? AdditionalMarkerPath = null);

/// <summary>Uses captured metadata only. Findings carry no permission to read content or modify a source.</summary>
public sealed class AnalysisRecipes
{
    public const ulong DefaultOldLargeBytes = 1_073_741_824;
    public const int DefaultOldLargeDays = 180;
    private const int MaximumAgeDays = 36_500;
    private readonly ImmutableHashSet<string> _rootIds;
    private readonly AnalysisFilter? _olderThan;

    public static ImmutableArray<AnalysisRecipeDefinition> Definitions { get; } =
    [
        new(AnalysisMetadataRecipe.LargestFiles, "largest-files", 1, AnalysisMsg.RecipeLargestFilesText,
            AnalysisMsg.RecipeLargestFilesRuleText, AnalysisMsg.RecipeLargestFilesLimitationsText),
        new(AnalysisMetadataRecipe.LargestFolders, "largest-folders", 1, AnalysisMsg.RecipeLargestFoldersText,
            AnalysisMsg.RecipeLargestFoldersRuleText, AnalysisMsg.RecipeLargestFoldersLimitationsText),
        new(AnalysisMetadataRecipe.OldLargeFiles, "old-large-files", 1, AnalysisMsg.RecipeOldLargeFilesText,
            AnalysisMsg.RecipeOldLargeFilesRuleText, AnalysisMsg.RecipeOldLargeFilesLimitationsText),
        new(AnalysisMetadataRecipe.DownloadsInstallers, "downloads-installers", 1, AnalysisMsg.RecipeDownloadsInstallersText,
            AnalysisMsg.RecipeDownloadsInstallersRuleText, AnalysisMsg.RecipeDownloadsInstallersLimitationsText),
        new(AnalysisMetadataRecipe.GeneratedBuildOutput, "generated-build-output", 1, AnalysisMsg.RecipeGeneratedBuildOutputText,
            AnalysisMsg.RecipeGeneratedBuildOutputRuleText, AnalysisMsg.RecipeGeneratedBuildOutputLimitationsText),
        new(AnalysisMetadataRecipe.ApplicationCache, "app-cache", 1, AnalysisMsg.RecipeApplicationCacheText,
            AnalysisMsg.RecipeApplicationCacheRuleText, AnalysisMsg.RecipeApplicationCacheLimitationsText),
        new(AnalysisMetadataRecipe.AllocationDifference, "allocation-difference", 1, AnalysisMsg.RecipeAllocationDifferenceText,
            AnalysisMsg.RecipeAllocationDifferenceRuleText, AnalysisMsg.RecipeAllocationDifferenceLimitationsText),
        new(AnalysisMetadataRecipe.ManySmallFiles, "many-small-files", 1, AnalysisMsg.RecipeManySmallFilesText,
            AnalysisMsg.RecipeManySmallFilesRuleText((long)AnalysisRecipePreviews.SmallFileBytes), AnalysisMsg.RecipeManySmallFilesLimitationsText),
        new(AnalysisMetadataRecipe.UnmeasuredLocations, "unmeasured-locations", 1, AnalysisMsg.RecipeUnmeasuredLocationsText,
            AnalysisMsg.RecipeUnmeasuredLocationsRuleText, AnalysisMsg.RecipeUnmeasuredLocationsLimitationsText),
        new(AnalysisMetadataRecipe.LargeExtraData, "large-extra-data", 1, AnalysisMsg.RecipeLargeExtraDataText,
            AnalysisMsg.RecipeLargeExtraDataRuleText, AnalysisMsg.RecipeLargeExtraDataLimitationsText)
    ];

    public AnalysisRecipeDefinition Definition { get; }
    public UInt128? MinimumBytes { get; }
    public int? MinimumAgeDays { get; }

    public AnalysisRecipes(AnalysisRecipeRequest request, ImmutableArray<RootBinding> roots, DateTimeOffset observedUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        Definition = Definitions.FirstOrDefault(definition => definition.Recipe == request.Recipe) ??
            throw new ArgumentOutOfRangeException(nameof(request));
        if (request.RootIds.IsDefaultOrEmpty || request.RootIds.Length > AnalysisLimits.Roots ||
            request.RootIds.Distinct(StringComparer.Ordinal).Count() != request.RootIds.Length ||
            request.RootIds.Any(id => !roots.Any(root => root.Id == id && root.Disposition == AnalysisRootDisposition.Active)))
            throw Fault.Attach(new ArgumentException(AnalysisMsg.ChooseDistinctCapturedLocationsWithRecorded, nameof(request)), AnalysisMsg.ChooseDistinctCapturedLocationsWithRecordedText);
        if (request.Recipe == AnalysisMetadataRecipe.DownloadsInstallers &&
            (request.RootIds.Length != 1 || !roots.Any(root => root.Id == request.RootIds[0] && root.Kind == AnalysisKind.Directory)))
            throw Fault.Attach(new ArgumentException(AnalysisMsg.ChooseOneCapturedDownloadsFolder, nameof(request)), AnalysisMsg.ChooseOneCapturedDownloadsFolderText);
        _rootIds = request.RootIds.ToImmutableHashSet(StringComparer.Ordinal);

        if (request.Recipe == AnalysisMetadataRecipe.OldLargeFiles)
        {
            MinimumBytes = request.MinimumBytes ?? DefaultOldLargeBytes;
            MinimumAgeDays = request.MinimumAgeDays ?? DefaultOldLargeDays;
            if (MinimumAgeDays is < 1 or > MaximumAgeDays || TimeSpan.FromDays(MinimumAgeDays.Value).Ticks > observedUtc.UtcTicks)
                throw Fault.Attach(new ArgumentOutOfRangeException(nameof(request), AnalysisMsg.ChooseAgeWithinLimit(MaximumAgeDays)), AnalysisMsg.ChooseAgeWithinLimitText(MaximumAgeDays));
            string instant = observedUtc.ToUniversalTime().AddDays(-MinimumAgeDays.Value).ToString("O", CultureInfo.InvariantCulture);
            // l10n: technical (a query of the filter language)
            _olderThan = AnalysisFilter.Parse($"modified<{instant}", TimeZoneInfo.Utc);
        }
        else if (request.MinimumBytes.HasValue || request.MinimumAgeDays.HasValue)
        {
            throw Fault.Attach(new ArgumentException(AnalysisMsg.SizeAgeThresholdsApplyToOld, nameof(request)), AnalysisMsg.SizeAgeThresholdsApplyToOldText);
        }
    }

    internal bool IncludesRoot(string id) => _rootIds.Contains(id);

    internal AnalysisRecipeFinding Evaluate(AnalysisNode node, AnalysisObject? recordedObject, AnalysisMeasurement rankingBytes,
        Func<ulong, AnalysisNode?> readPath, Func<AnalysisNode, string, AnalysisNode?> readChild)
    {
        if (!IncludesRoot(node.RootId)) return new(AnalysisRecipeMatch.OutsideScope);
        if (node.Kind != AnalysisKind.File) return new(AnalysisRecipeMatch.NoMatch);
        if (!node.IncludedByPolicy || node.MetadataState == MeasurementState.Excluded || node.Cloud == true)
            return new(AnalysisRecipeMatch.Excluded);
        if (node.MetadataState != MeasurementState.Known) return new(AnalysisRecipeMatch.Unknown);

        return Definition.Recipe switch
        {
            AnalysisMetadataRecipe.LargestFiles => rankingBytes.IsKnown
                ? new(AnalysisRecipeMatch.Candidate, AnalysisMsg.KnownSizeInSelectedMeasureText)
                : new(AnalysisRecipeMatch.Unknown),
            AnalysisMetadataRecipe.OldLargeFiles => OldLarge(node, recordedObject),
            AnalysisMetadataRecipe.DownloadsInstallers => Downloads(node),
            AnalysisMetadataRecipe.GeneratedBuildOutput => Generated(node, readPath, readChild),
            AnalysisMetadataRecipe.ApplicationCache => Cache(node, readPath, readChild),
            _ => throw Fault.New<InvalidOperationException>(AnalysisMsg.InvalidMetadataRecipeText)
        };
    }

    private AnalysisRecipeFinding OldLarge(AnalysisNode node, AnalysisObject? recordedObject)
    {
        if (recordedObject?.LogicalLength is not { IsKnown: true, Value: { } size }) return new(AnalysisRecipeMatch.Unknown);
        if (size < MinimumBytes!.Value) return new(AnalysisRecipeMatch.NoMatch);
        var item = new AnalysisFilterItem(node, recordedObject, "", AnalysisMeasurement.Missing(MeasurementState.Unsupported));
        return _olderThan!.Evaluate(item) switch
        {
            AnalysisTruth.True => new(AnalysisRecipeMatch.Candidate, AnalysisMsg.SizeAndAgeMeetThresholdsText),
            AnalysisTruth.False => new(AnalysisRecipeMatch.NoMatch),
            _ => new(AnalysisRecipeMatch.Unknown)
        };
    }

    private static AnalysisRecipeFinding Downloads(AnalysisNode node)
    {
        if (!AnalysisRawNames.HasLosslessText(node)) return new(AnalysisRecipeMatch.Unknown);
        string extension = AnalysisNames.Extension(node.Name);
        return AnalysisClassification.Family(node.Name) == "archive" ||
            extension.ToLowerInvariant() is "exe" or "msi" or "msix" or "appx" or "deb" or "rpm" or "pkg" or "appimage"
            ? new(AnalysisRecipeMatch.Candidate, AnalysisMsg.ArchiveOrInstallerExtensionText)
            : new(AnalysisRecipeMatch.NoMatch);
    }

    private static AnalysisRecipeFinding Generated(AnalysisNode node, Func<ulong, AnalysisNode?> readPath,
        Func<AnalysisNode, string, AnalysisNode?> readChild)
    {
        if (!AnalysisRawNames.HasLosslessText(node)) return new(AnalysisRecipeMatch.Unknown);
        if (node.Name is not ("project.assets.json" or "project.nuget.cache")) return new(AnalysisRecipeMatch.NoMatch);
        var output = Parent(node, readPath);
        if (!NamedDirectory(output, "obj")) return new(AnalysisRecipeMatch.Unknown);
        var project = Parent(output!, readPath);
        if (project is null || !AnalysisRawNames.HasLosslessText(project) || project.Name.Length > 240 ||
            !AnalysisNames.IsOrdinaryChild(project.Name, windows: true)) return new(AnalysisRecipeMatch.Unknown);
        foreach (string extension in ProjectExtensions)
        {
            var marker = Marker(project, project.Name + extension, readChild);
            if (marker is not null)
                return new(AnalysisRecipeMatch.Candidate, AnalysisMsg.KnownRestoreFileText,
                    output!.Id, marker.Id);
        }
        return new(AnalysisRecipeMatch.Unknown);
    }

    [Technical]
    private static readonly ImmutableArray<string> ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];

    private static AnalysisRecipeFinding Cache(AnalysisNode node, Func<ulong, AnalysisNode?> readPath,
        Func<AnalysisNode, string, AnalysisNode?> readChild)
    {
        if (!AnalysisRawNames.HasLosslessText(node)) return new(AnalysisRecipeMatch.Unknown);
        if (!IsCacheEntry(node.Name)) return new(AnalysisRecipeMatch.NoMatch);
        var data = Parent(node, readPath);
        if (!NamedDirectory(data, "Cache_Data")) return new(AnalysisRecipeMatch.NoMatch);
        var cache = Parent(data!, readPath);
        if (!NamedDirectory(cache, "Cache")) return new(AnalysisRecipeMatch.Unknown);
        var profile = Parent(cache!, readPath);
        if (!NamedDirectory(profile, "Default")) return new(AnalysisRecipeMatch.Unknown);
        var userData = Parent(profile!, readPath);
        if (!NamedDirectory(userData, "User Data")) return new(AnalysisRecipeMatch.Unknown);
        var application = Parent(userData!, readPath);
        if (!NamedDirectory(application, "Chrome") || !NamedDirectory(Parent(application!, readPath), "Google"))
            return new(AnalysisRecipeMatch.Unknown);
        var localState = Marker(userData!, "Local State", readChild);
        var preferences = Marker(profile!, "Preferences", readChild);
        return localState is not null && preferences is not null
            ? new(AnalysisRecipeMatch.Candidate, AnalysisMsg.KnownCacheEntryFileText,
                data!.Id, localState.Id, preferences.Id)
            : new(AnalysisRecipeMatch.Unknown);
    }

    private static bool IsCacheEntry(string name)
    {
        if (name == "index") return true;
        if (name.Length != 18 || name[16] != '_' || name[17] is not ('0' or '1')) return false;
        foreach (char c in name.AsSpan(0, 16))
            if (!char.IsAsciiHexDigitLower(c)) return false;
        return true;
    }

    private static bool Observed(AnalysisNode? node, AnalysisKind kind) => node is not null && node.Kind == kind &&
        node.IncludedByPolicy && node.MetadataState == MeasurementState.Known && node.Cloud != true;

    private static AnalysisNode? Parent(AnalysisNode node, Func<ulong, AnalysisNode?> readPath)
    {
        if (node.ParentId == 0) return null;
        var parent = readPath(node.ParentId);
        return Observed(parent, AnalysisKind.Directory) && parent!.Id == node.ParentId && parent.RootId == node.RootId ? parent : null;
    }

    private static bool NamedDirectory(AnalysisNode? node, [Technical] string name) => node is not null && node.Name == name && AnalysisRawNames.HasLosslessText(node);

    private static AnalysisNode? Marker(AnalysisNode parent, [Technical] string name, Func<AnalysisNode, string, AnalysisNode?> readChild)
    {
        var child = readChild(parent, name);
        return Observed(child, AnalysisKind.File) && child!.ParentId == parent.Id && child.RootId == parent.RootId &&
            child.Name == name && AnalysisRawNames.HasLosslessText(child) ? child : null;
    }
}
