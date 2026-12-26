extern alias tool;

using FileCat.Localization.Tests.Support;
using AccessorNames = tool::FileCat.Localization.Tool.AccessorNames;
using MessageNames = tool::FileCat.Localization.Tool.MessageNames;

namespace FileCat.Localization.Tests;

/// <summary>The algorithm that names a message by its English text (<c>CONVERSION_RULES.md</c> §2.2).</summary>
public sealed class MessageNameTests
{
    [Theory]
    // The examples of the specification.
    [InlineData("Removed {count} items from the result set. Nothing was deleted.", "RemovedCountItemsFromResultSet")]
    [InlineData("There is no target panel. Type the folder to copy to.", "ThereNoTargetPanelTypeFolder")]
    [InlineData("Move “{name}” to the Recycle Bin", "MoveNameToRecycleBin")]
    [InlineData("DELETE PERMANENTLY", "DeletePermanently")]
    // The small words go when two others remain.
    [InlineData("Copy", "Copy")]
    [InlineData("Stop copying", "StopCopying")]
    [InlineData("The", "The")]
    [InlineData("On", "On")]
    [InlineData("On or off", "OnOrOff")]
    [InlineData("Is a folder", "IsAFolder")]
    [InlineData("A file", "AFile")]
    [InlineData("Open the file", "OpenFile")]
    [InlineData("a b c", "BC")]
    [InlineData("An error of the drive", "ErrorDrive")]
    [InlineData("The archive was changed by another program while it was open", "ArchiveChangedByAnotherProgramWhile")]
    [InlineData("Every file is in the Recycle Bin", "EveryFileRecycleBin")]
    // A placeholder gives its name, and is never a small word.
    [InlineData("{name}", "Name")]
    [InlineData("{count} files", "CountFiles")]
    [InlineData("{count} of {total}", "CountTotal")]
    [InlineData("“{name}” and “{other}” are the same file.", "NameOtherSameFile")]
    [InlineData("Press {enter} to go on.", "PressEnterToGo")]
    [InlineData("Rename “{name}” to “{newName}”?", "RenameNameToNewName")]
    [InlineData("Preview: {name} · {size}", "PreviewNameSize")]
    [InlineData("Elapsed: {elapsed}, left: {left}", "ElapsedElapsedLeftLeft")]
    // Words end at spaces, hyphens, slashes and line breaks, and nowhere else.
    [InlineData("Read-only", "ReadOnly")]
    [InlineData("Yes/No", "YesNo")]
    [InlineData("No\nsecond line", "NoSecondLine")]
    [InlineData("Don't ask again", "DontAskAgain")]
    [InlineData("This command's shortcut", "ThisCommandsShortcut")]
    [InlineData(@"C:\Windows is protected", "CWindowsProtected")]
    [InlineData("Copy to…", "CopyTo")]
    [InlineData("Size (bytes)", "SizeBytes")]
    // Words in capitals.
    [InlineData("OK", "Ok")]
    [InlineData("NTFS compression", "NtfsCompression")]
    [InlineData("SHA-256 of the file", "Sha256File")]
    [InlineData("FILE or FOLDER", "FileFolder")]
    [InlineData("FileCat could not start", "FileCatCouldNotStart")]
    [InlineData("USB 3 drive", "Usb3Drive")]
    [InlineData("x86 and x64", "X86X64")]
    // A name begins with a letter.
    [InlineData("100 files", "N100Files")]
    [InlineData("7-Zip archive", "N7ZipArchive")]
    [InlineData("1 of 2 volumes", "N12Volumes")]
    [InlineData("20 % faster", "N20Faster")]
    // What a name cannot hold.
    [InlineData("Résumé copying", "RsumCopying")]
    [InlineData("中文", "Text")]
    [InlineData("…", "Text")]
    [InlineData("?", "Text")]
    // Six words, and no more than 48 characters.
    [InlineData("Select all files that match the pattern in this folder", "SelectAllFilesThatMatchPattern")]
    [InlineData("Incomprehensibilities characterization counterrevolutionaries notwithstanding", "IncomprehensibilitiesCharacterization")]
    public void Name_algorithm(string text, string name) => Assert.Equal(name, MessageNames.Of(text, _ => false));

    [Fact]
    public void Name_collision_appends_words_then_numbers()
    {
        const string text = "Select all files that match the pattern in this folder";
        var taken = new HashSet<string>();
        string[] names = [.. Enumerable.Range(0, 5).Select(_ =>
        {
            string name = MessageNames.Of(text, taken.Contains);
            taken.Add(name);
            return name;
        })];
        Assert.Equal(["SelectAllFilesThatMatchPattern", "SelectAllFilesThatMatchPatternThis", "SelectAllFilesThatMatchPatternThisFolder", "SelectAllFilesThatMatchPatternThisFolder2", "SelectAllFilesThatMatchPatternThisFolder3"], names);
        Assert.Equal("Stop2", MessageNames.Of("Stop", n => n == "Stop"));
        // The seventh word would make the name too long.
        Assert.Equal("ArchivedCompressedEncryptedProtectedSignedFiles2", MessageNames.Of("Archived compressed encrypted protected signed files everywhere", n => n == "ArchivedCompressedEncryptedProtectedSignedFiles"));
    }

    [Fact]
    public void Name_longer_than_48_characters_is_cut()
    {
        string word = "A" + new string('b', 59);
        Assert.Equal(word[..48], MessageNames.Of(word, _ => false));
        Assert.Equal(word[..47] + "2", MessageNames.Of(word, n => n == word[..48]));
        Assert.Equal(word[..46] + "10", MessageNames.Of(word, n => !n.EndsWith("10", StringComparison.Ordinal)));
    }

    /// <summary>The message X has the accessor X and may get XText; neither may be another message's, nor hide a member of every class.</summary>
    [Fact]
    public void Name_leaves_room_for_the_accessors_of_others()
    {
        var taken = AccessorNames.TakenBy(["Copy", "MoveText"]);
        Assert.Equal(["Copy", "CopyText", "MoveText", "MoveTextText"], taken.Order(StringComparer.Ordinal));
        Assert.All(["Copy", "CopyText", "Move", "ToString", "GetType", "Equals"], n => Assert.True(AccessorNames.Collides(n, taken), n));
        Assert.All(["Copy2", "Stop"], n => Assert.False(AccessorNames.Collides(n, taken), n));
    }

    [Fact]
    public void Name_verb_prints_the_algorithms_name()
    {
        using var repository = new FixtureRepository();
        repository.WriteMessages("""    "StopCopying": { "text": "Stop copying", "role": "button", "note": "Button of a sample." }""");
        Assert.Equal(["StopCopying"], FixtureRepository.Run("name", "--root", repository.Root, "Stop copying").Output);
        Assert.Equal(["StopCopying2"], FixtureRepository.Run("name", "--root", repository.Root, "Stop copying", "--area", "Core.Sample").Output);
        Assert.Equal(["StopCopying"], FixtureRepository.Run("name", "--root", repository.Root, "Stop copying", "--area", "Core.Another").Output);
        Assert.Equal(2, FixtureRepository.Run("name", "--root", repository.Root).ExitCode);
    }
}
