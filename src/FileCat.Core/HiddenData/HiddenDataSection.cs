using System.Globalization;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.HiddenData;

/// <summary>
/// A file's streams and attributes in its file-system record (D-56 with D-55): each with its size and what it says
/// (a download's origin, a quarantine flag, a hidden note), so the record answers "what else does this file carry".
/// Alt+Shift+Enter lists them to view, copy out, or delete.
/// </summary>
public static class HiddenDataSection
{
    private const int MaxRows = 40;
    private const int ReadBytes = 4096;

    /// <summary>
    /// Test observation of this value-bearing legacy acquisition (names and value excerpts), raised before any query.
    /// The metadata-only details routes must never raise it; nothing in the application subscribes.
    /// </summary>
    internal static event Action<string>? Acquiring;

    public static InspectionSection? Of(IHiddenData hidden, string path)
    {
        Acquiring?.Invoke(path);
        if (!hidden.IsSupported) return null;
        IReadOnlyList<HiddenItem> items;
        try { items = hidden.List(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (items.Count == 0) return null;
        var rows = new List<LocalizedText[]>();
        foreach (var item in items.Take(MaxRows))
        {
            LocalizedText said;
            try { said = HiddenDataDecoder.Describe(item, hidden.Read(path, item, ReadBytes)).Summary; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { said = HiddenDataMsg.NotReadText(ErrorText.ForPeople(ex)); }
            rows.Add([ReportValues.Outside(item.Name), item.KindText, item.Size >= 0 ? ReportValues.Count(item.Size) : ReportValues.Code("?"), said]);
        }
        return new InspectionSection(HiddenDataMsg.StreamsAndAttributesText(items.Count), [])
        {
            Table = new InspectionTable([HiddenDataMsg.FieldNameText, HiddenDataMsg.FieldKindText, HiddenDataMsg.FieldBytesText, HiddenDataMsg.ColumnSaysText], rows)
            {
                More = items.Count > MaxRows ? HiddenDataMsg.MoreNotListedText(items.Count - MaxRows) : null,
            },
            Lines = [HiddenDataMsg.ListKeysText()],
        };
    }
}
