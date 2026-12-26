using FileCat.Tests;

namespace FileCat.Terminal.Tests;

/// <summary>
/// The five key rows that have a second form while their review shows its complete paths: deleting, renaming and uploading on a
/// device, and moving and copying with a server. Escape goes back to the review's list there.
/// </summary>
public sealed class ReviewKeysTests
{
    /// <summary>Each row as it was before it became a message, for a review whose details are closed.</summary>
    public static TheoryData<string, string[]> Rows => new()
    {
        { "Mtp.DeleteKeys", ["Enter Delete permanently  F3 Complete path  Esc Cancel", "Enter Delete  F3 Path  Esc Cancel"] },
        { "Mtp.DeleteUnavailableKeys", ["Delete unavailable   F3 Path   Esc Cancel"] },
        { "Mtp.RenameKeys", ["Enter Rename  F3 Complete paths  Ctrl+U Clear  Esc Cancel", "Enter Rename  F3 Paths  Esc Cancel"] },
        { "Mtp.RenameUnavailableKeys", ["Rename unavailable   F3 Paths   Esc Cancel"] },
        { "Mtp.UploadKeys", ["Enter Copy  F9 Queue  F3 Paths  Esc Cancel", "Enter Copy  F9 Queue  Esc Cancel"] },
        { "Mtp.UploadKeysWithHiddenMarks", ["Enter Copy  F9 Queue  F3 Paths  F4 Hidden  Esc Cancel", "Enter Copy  F9 Queue  F4 Hidden  Esc Cancel"] },
        { "Mtp.UploadUnavailableKeys", ["Copy unavailable   Esc Cancel"] },
        { "Mtp.UploadUnavailableKeysWithHiddenMarks", ["Copy unavailable   F4 Hidden   Esc Cancel"] },
        { "Remote.MoveKeys", ["Enter/F8 Move   F9 Queue   Esc Cancel", "Enter/F8 Move  F9 Queue  Esc Cancel"] },
        { "Remote.MoveKeysWithHiddenMarks", ["Enter/F8 Move   F9 Queue   F4 Hidden marks   Esc Cancel", "Enter/F8 Move  F9 Queue  F4 Hidden  Esc Cancel"] },
        { "Remote.TransferKeys", ["Enter/F8 Start   F9 Queue   F2 Conflict   F6 Verify   Esc Cancel", "Enter/F8 Start  F9 Queue  F2 Rule  F6 Verify  Esc Cancel"] },
        { "Remote.TransferKeysWithHiddenMarks", ["Enter/F8 Start   F9 Queue   F2 Conflict   F4 Hidden   F6 Verify   Esc Cancel", "Enter Start  F9 Queue  F4 Hidden  Esc Cancel"] },
        { "Remote.TransferUnavailableKeys", ["Start unavailable   Esc Cancel"] },
        { "Remote.TransferUnavailableKeysWithHiddenMarks", ["Start unavailable   F4 Hidden   Esc Cancel"] },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_of_the_five_rows_has_both_members(string name, string[] steps)
    {
        var message = CatalogForTests.Find("Terminal." + name);
        Assert.Equal(["[review]", "[details]"], message.VariantKeys);
        Assert.Equal(steps.Length, message.Steps);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Details_rows_say_List_where_review_rows_say_Cancel(string name, string[] steps)
    {
        var message = CatalogForTests.Find("Terminal." + name);
        foreach (var (index, text) in steps.Index())
        {
            Assert.Equal(text, CatalogForTests.Sample(message, "[review]", index + 1).ToString());
            Assert.Equal(text.Replace("Esc Cancel", "Esc List", StringComparison.Ordinal), CatalogForTests.Sample(message, "[details]", index + 1).ToString());
        }
    }
}
