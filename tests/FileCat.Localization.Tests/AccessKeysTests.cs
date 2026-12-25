using FileCat.Core.Localization;

namespace FileCat.Localization.Tests;

/// <summary>The marker before the letter that reaches a control with Alt (<c>docs/design/localization/CATALOG_FORMAT.md</c> §5).</summary>
public sealed class AccessKeysTests
{
    [Theory]
    [InlineData("_File", "File")]
    [InlineData("Save _as…", "Save as…")]
    [InlineData("File", "File")]
    [InlineData("", "")]
    [InlineData("_File _now", "File _now")] // the first one alone is a marker
    [InlineData("File_", "File_")]
    public void Strip_removes_the_marker(string text, string expected) => Assert.Equal(expected, AccessKeys.Strip(text));

    [Theory]
    [InlineData("文件(_F)", "文件")]
    [InlineData("另存为(_A)…", "另存为…")]
    [InlineData("文件(_1)", "文件(1)")]
    [InlineData("文件(_文)", "文件(文)")]
    [InlineData("Files (_all)", "Files (all)")]
    public void Strip_removes_a_parenthesized_Latin_letter(string text, string expected) => Assert.Equal(expected, AccessKeys.Strip(text));

    [Theory]
    [InlineData("A__B", "A_B", null)]
    [InlineData("A__B _C", "A_B C", 'C')]
    [InlineData("___A", "_A", 'A')]
    [InlineData("__", "_", null)]
    public void Doubled_underscore_is_literal(string text, string expected, char? key)
    {
        Assert.Equal(expected, AccessKeys.Strip(text));
        Assert.Equal(key, AccessKeys.KeyOf(text));
    }

    [Theory]
    [InlineData("_File", 'F')]
    [InlineData("Save _as…", 'a')]
    [InlineData("文件(_F)", 'F')]
    [InlineData("_Šifrovat", 'Š')]
    [InlineData("File", null)]
    [InlineData("File_", null)]
    [InlineData("", null)]
    public void KeyOf_returns_the_marked_character(string text, char? expected) => Assert.Equal(expected, AccessKeys.KeyOf(text));

    [Fact]
    public void ForAvalonia_keeps_one_marker()
    {
        foreach (string text in new[] { "_File", "文件(_F)", "A__B", "Save _as" })
        {
            Assert.Equal(text, AccessKeys.ForAvalonia(text, macOS: false, latinInParentheses: true));
            Assert.Equal(text, AccessKeys.ForAvalonia(text, macOS: true, latinInParentheses: false));
        }
    }

    /// <summary>macOS has no access keys. A letter that stands there only as one would mean nothing; a letter of the text stays.</summary>
    [Fact]
    public void MacOS_strips_the_Latin_letter_in_parentheses_and_keeps_a_marked_letter()
    {
        Assert.Equal("文件", AccessKeys.ForAvalonia("文件(_F)", macOS: true, latinInParentheses: true));
        Assert.Equal("另存为…", AccessKeys.ForAvalonia("另存为(_A)…", macOS: true, latinInParentheses: true));
        Assert.Equal("A__B", AccessKeys.ForAvalonia("A__B", macOS: true, latinInParentheses: true));
        Assert.Equal("_Soubor", AccessKeys.ForAvalonia("_Soubor", macOS: true, latinInParentheses: false));
    }
}
