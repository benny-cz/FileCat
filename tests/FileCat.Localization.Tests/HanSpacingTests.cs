using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// The space that Chinese has between one of its characters and a Latin letter or a digit. A translation writes none beside a
/// placeholder, because it cannot know what the value begins with (<c>docs/design/localization/FORMATTING.md</c> §10).
/// </summary>
public sealed class HanSpacingTests
{
    private static readonly SampleMessages Sample = new("""
        "Retry": { "text": "Retrying in {duration}", "args": { "duration": "duration" }, "role": "status" },
        "Copied": { "text": "Copied {size}", "args": { "size": "size" }, "role": "status" },
        "Press": { "text": "Press {key} to stop the job", "args": { "key": "key" }, "role": "status" },
        "Folder": { "text": "Open {path} in a new tab", "args": { "path": "path" }, "role": "status" },
        "Nested": { "text": "Finished: {text} done.", "args": { "text": "msg" }, "role": "status" },
        "Quoted": { "text": "Copy “{name}” to the archive", "args": { "name": "name" }, "role": "status" },
        "Written": { "text": "All {count} files of the archive", "args": { "count": "count" }, "role": "status" }
        """,
        ("zh-Hans", "Retry", "将在{duration}后重试"), ("zh-Hans", "Copied", "已复制{size}"), ("zh-Hans", "Press", "按{key}停止作业"), ("zh-Hans", "Folder", "在新标签页中打开{path}文件夹"),
        ("zh-Hans", "Nested", "完成{text}了。"), ("zh-Hans", "Quoted", "将“{name}”复制到存档"), ("zh-Hans", "Written", "FileCat文件共{count}个"),
        ("de", "Copied", "字{size}字"));

    [Fact]
    public void Space_only_where_Han_meets_Latin_or_a_digit_at_a_placeholder_edge()
    {
        using var scope = SeedLanguages.Use("zh-Hans", "zh-CN");

        Assert.Equal("将在 3 分钟后重试", Sample.Text("Retry", MessageArg.Duration(TimeSpan.FromMinutes(3))));
        Assert.Equal("已复制 512{00A0}字节", Shown(Sample.Text("Copied", MessageArg.Size(512))));
        Assert.Equal("已复制 1.5{00A0}MB", Shown(Sample.Text("Copied", MessageArg.Size(1_572_864))));

        // The name of the Space key is Chinese and needs none, that of any other key has one on each side.
        Assert.Equal("按空格停止作业", Sample.Text("Press", MessageArg.Key(KeyNames.Chord("Space"))));
        Assert.Equal("按 Ctrl+F4 停止作业", Sample.Text("Press", MessageArg.Key(KeyNames.Chord("Ctrl+F4"))));

        // A path in Chinese letters, one that ends in Latin ones, and one that begins with a sign.
        Assert.Equal("在新标签页中打开 C:\\工作文件夹", Sample.Text("Folder", MessageArg.Path(new PathValue(@"C:\工作", PathSyntax.Windows))));
        Assert.Equal("在新标签页中打开工作/work 文件夹", Sample.Text("Folder", MessageArg.Path(new PathValue("工作/work", PathSyntax.Slash))));
        Assert.Equal("在新标签页中打开/work 文件夹", Sample.Text("Folder", MessageArg.Path(new PathValue("/work", PathSyntax.Slash))));

        // Quotation marks take none, and what the translation has written itself stays as it is.
        Assert.Equal("将“a.txt”复制到存档", Sample.Text("Quoted", MessageArg.Name("a.txt")));
        Assert.Equal("FileCat文件共 3 个", Sample.Text("Written", MessageArg.Count(3)));
    }

    [Fact]
    public void Text_inside_a_text_has_the_space_at_its_own_edges()
    {
        using var scope = SeedLanguages.Use("zh-Hans", "zh-CN");

        Assert.Equal("完成已复制 1.5{00A0}KB 了。", Shown(Sample.Text("Nested", Sample.Text("Copied", MessageArg.Size(1536)))));
        Assert.Equal("完成 done 了。", Sample.Text("Nested", LocalizedText.Rendered("done")));
        Assert.Equal("完成了。", Sample.Text("Nested", MessageArg.Msg(null)));
        Assert.Equal(["完成已复制 ", "1.5{00A0}KB", " 了。"], Sample.Text("Nested", Sample.Text("Copied", MessageArg.Size(1536))).ToSegments().Select(s => Shown(s.Text)));
    }

    [Fact]
    public void No_space_in_a_language_without_the_field()
    {
        using var scope = SeedLanguages.Use("de", "de-DE");

        Assert.Equal("字1,5{00A0}MB字", Shown(Sample.Text("Copied", MessageArg.Size(1_572_864))));
    }

    private static string Shown(string text) => TestRows.Cell(text);
}
