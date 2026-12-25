using System.Collections.Immutable;
using System.Globalization;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;

namespace FileCat.Core.Search;

/// <summary>Pure admission for the actual FileSystemInfo.Attributes projection; no stat, provider or content read.</summary>
public static class NativeSearchPredicates
{
    public sealed record Unavailable(FileAttributes Attribute, LocalizedText Name, LocalizedText Reason);
    public const FileAttributes Portable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Directory;
    public const FileAttributes Windows = Portable | FileAttributes.Archive | FileAttributes.System |
        FileAttributes.SparseFile | FileAttributes.ReparsePoint | FileAttributes.Compressed | FileAttributes.Offline | FileAttributes.Encrypted;

    public static FileAttributes Supported(bool windows, bool nativeScope = true) => nativeScope ? windows ? Windows : Portable : FileAttributes.Directory;
    public static bool HasNativeMask(FileAttributes set, FileAttributes clear) => ((set | clear) & ~FileAttributes.Directory) != 0;
    public static bool HasNativeScope(IReadOnlyList<(ItemRef Item, string Relative)>? within) =>
        within is not { Count: > 0 } || within.Any(r => r.Item.FileSystemPath is not null);
    public static LocalizedText Name(FileAttributes attribute) => attribute switch
    {
        FileAttributes.Archive or FileAttributes.System or FileAttributes.Compressed or FileAttributes.Encrypted or FileAttributes.ReparsePoint
            or FileAttributes.SparseFile or FileAttributes.Offline or FileAttributes.Directory or FileAttributes.Hidden or FileAttributes.ReadOnly
            => SearchMsg.AttributeNameText(attribute),
        _ => Enum.IsDefined(attribute) ? SearchMsg.AttributeNamedText(attribute.ToString())
            : SearchMsg.AttributeUnknownText(((uint)attribute).ToString("X8", CultureInfo.InvariantCulture)),
    };
    public static LocalizedText Help(FileAttributes attribute) => attribute switch
    {
        FileAttributes.Offline => SearchMsg.TestsOnlyWindowsOfflineAttributeBitText,
        FileAttributes.SparseFile => SearchMsg.TestsWindowsSparseFileAttributeItDoesText,
        FileAttributes.ReparsePoint => SearchMsg.TestsWindowsReparsePointAttributeIncludingText,
        FileAttributes.Compressed => SearchMsg.TestsWindowsCompressedAttributeItDoesText,
        FileAttributes.Encrypted => SearchMsg.TestsWindowsEncryptedEfsAttributeItText,
        FileAttributes.ReadOnly => SearchMsg.TestsFileSystemInfoAttributesReadOnlyProjectionText,
        _ => SearchMsg.TestsFileSystemInfoAttributesProjectionThisText,
    };

    public static ImmutableArray<Unavailable> Issues(FileAttributes active, bool windows, bool nativeScope = true)
    {
        uint unsupported = (uint)(active & ~Supported(windows, nativeScope));
        var items = ImmutableArray.CreateBuilder<Unavailable>();
        for (int bit = 0; bit < 32; bit++)
        {
            uint mask = 1u << bit;
            if ((unsupported & mask) == 0) continue;
            var attribute = (FileAttributes)mask;
            items.Add(new(attribute, Name(attribute), nativeScope
                ? SearchMsg.FileCatHasNoQualifiedPredicateThisText
                : SearchMsg.SelectedScopeContainsNoLocalFilesystemText));
        }
        return items.ToImmutable();
    }

    public static bool Validate(SearchQuery query, out LocalizedText? error) =>
        Validate(query.AttributesSet, query.AttributesClear, query.WithinResults, query.CarriesHiddenData is not null, out error);

    public static bool Validate(FileAttributes set, FileAttributes clear, IReadOnlyList<(ItemRef Item, string Relative)>? within, bool extraData, out LocalizedText? error)
    {
        if ((set & clear) != 0)
        {
            error = SearchMsg.AttributeCannotBothRequiredExcludedOpenText;
            return false;
        }
        var issues = Issues(set | clear, OperatingSystem.IsWindows(), HasNativeScope(within));
        if (!issues.IsEmpty)
        {
            error = Fmt.Sentences([.. issues.Select(issue => Fmt.LabelValue(issue.Name, issue.Reason)), SearchMsg.OpenAdvancedCriteriaText]);
            return false;
        }
        if (extraData && !HasNativeScope(within))
        {
            error = SearchMsg.ExtraDataCriterionRequiresLocalFilesystemText;
            return false;
        }
        error = null;
        return true;
    }
}
