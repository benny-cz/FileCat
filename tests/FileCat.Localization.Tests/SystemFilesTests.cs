extern alias tool;

using System.Text;
using System.Xml;
using System.Xml.Linq;
using FileCat.Localization.Tests.Support;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary><c>system</c>: what operating systems and stores show of FileCat (<c>docs/design/localization/UI_AND_PLATFORMS.md</c> §7.5 and §8).</summary>
public sealed class SystemFilesTests : IDisposable
{
    private const string Folder = "eng/localization/messages/FileCat.System", Tail = "$(filecat.requester)$(filecat.target)$(filecat.scope)$(filecat.changes)";
    private const string FlatpakMetainfo = "eng/flatpak/eu.filecat.FileCat.metainfo.xml", SecondParagraph = "<p>The second paragraph stands before a list.</p>";
    private const string Metainfo = "eng/linux/io.github.benny_cz.FileCat.metainfo.xml", Policy = "src/FileCat.Permissions.Linux/org.filecat.permissions.policy";

    private static readonly string Product = Repository.FindRoot(AppContext.BaseDirectory)!;

    private readonly FixtureRepository _files = new();

    public SystemFilesTests()
    {
        _files.RemoveCatalogs();
        Messages("AppStream", """
            "Summary": { "text": "A file manager for tests", "role": "system" },
            "Paragraph1": { "text": "The first paragraph has two lines in the file.", "role": "system" },
            "Paragraph2": { "text": "The second paragraph stands before a list.", "role": "system" },
            "FlatpakParagraph2": { "text": "The second paragraph of the Flatpak is its own.", "role": "system" },
            "Item1": { "text": "The first item of the list", "role": "system" },
            "Item2": { "text": "The second item of the list", "role": "system" },
            "Caption1": { "text": "One panel & a dialog", "role": "system", "note": "A caption." },
            "Keywords": { "text": "files;folders;commander", "role": "keywords", "note": "Search words." }
            """);
        _files.Write(Metainfo, """
            <?xml version="1.0" encoding="UTF-8"?>
            <component type="desktop-application">
              <name>FileCat</name>
              <summary>A file manager for tests</summary>
              <description>
                <p>
                  The first paragraph
                  has two lines in the file.
                </p>
                <p>The second paragraph stands before a list.</p>
                <ul><li>The first item of the list</li><li>The second item of the list</li></ul>
              </description>
              <keywords><keyword>files</keyword><keyword>folders</keyword><keyword>commander</keyword></keywords>
              <screenshots><screenshot><caption>One panel &amp; a dialog</caption></screenshot></screenshots>
            </component>

            """);
        _files.Write(FlatpakMetainfo, File.ReadAllText(_files.Full(Metainfo)).Replace(SecondParagraph, "<p>The second paragraph of the Flatpak is its own.</p>", StringComparison.Ordinal));
        Questions("Allow FileCat to look at this object?", "Look at an object of FileCat");
    }

    public void Dispose() => _files.Dispose();

    private void Messages(string area, string messages) => _files.WriteMessages(messages, SystemVerb.Component, Folder, area);

    /// <summary>Writes the area of the policy and the policy file itself, with one action.</summary>
    private void Questions(string question, string description)
    {
        Messages("Policy", $$"""
            "LookUpDescription": { "text": "{{description}}", "role": "system" },
            "LookUpMessage": { "text": "{{question}}", "role": "system", "max": 100 }
            """);
        _files.Write(Policy, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE policyconfig PUBLIC "-//freedesktop//DTD PolicyKit Policy Configuration 1.0//EN"
             "http://www.freedesktop.org/standards/PolicyKit/1.0/policyconfig.dtd">
            <policyconfig>
              <action id="org.filecat.tests.look-up">
                <description>{description}</description>
                <message>{question}{Tail}</message>
              </action>
            </policyconfig>

            """);
    }

    private ToolRun Run(string kind, params string[] options) =>
        FixtureRepository.Run(["system", "--root", _files.Root, "--kind", kind, "--out", _files.Full("obj"), .. options]);

    [Theory]
    [InlineData("desktop-entry", "desktop-entry.lines")]
    [InlineData("appstream", "io.github.benny_cz.FileCat.metainfo.xml")]
    [InlineData("appstream-flatpak", "eu.filecat.FileCat.metainfo.xml")]
    [InlineData("polkit", "org.filecat.permissions.policy")]
    [InlineData("winget", "winget.en-US.yaml")]
    public void English_files_equal_the_baseline(string kind, string file)
    {
        string folder = _files.Full("obj");

        var run = FixtureRepository.Run("system", "--root", Product, "--kind", kind, "--out", folder, "--english-only");

        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        Assert.Empty(run.Output);
        Assert.Equal([file], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
        Assert.Equal(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "baseline", file)), File.ReadAllBytes(Path.Combine(folder, file)));
    }

    [Fact]
    public void Winget_manifest_has_the_fields_of_the_baseline()
    {
        string folder = _files.Full("winget");

        var (exit, said) = PowerShellScript.Run("eng/winget/New-FileCatManifest.ps1", "-Version", "1.2.3", "-InstallerSha256", new string('a', 64),
            "-OutputDirectory", folder, "-TextTool", typeof(SystemVerb).Assembly.Location);

        Assert.True(exit == 0, said);
        // The three files are there, and the script says where.
        string manifests = Path.Combine(folder, "manifests", "b", "benny-cz", "FileCat", "1.2.3"), name = Path.Combine(manifests, "benny-cz.FileCat");
        Assert.Equal(Path.GetFullPath(manifests), Path.GetFullPath(said.Trim()));
        Assert.Equal([name + ".installer.yaml", name + ".locale.en-US.yaml", name + ".yaml"], Directory.EnumerateFiles(manifests).Order(StringComparer.Ordinal));
        string[] lines = File.ReadAllText(name + ".locale.en-US.yaml").Split("\r\n");
        int before = Array.IndexOf(lines, "LicenseUrl: https://github.com/benny-cz/FileCat/blob/v1.2.3/LICENSE");
        int after = Array.IndexOf(lines, "ReleaseNotesUrl: https://github.com/benny-cz/FileCat/releases/tag/v1.2.3");
        Assert.True(before > 0);
        Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "baseline", "winget.en-US.yaml")), lines[(before + 1)..after]);
    }

    [Fact]
    public void Template_text_equals_the_catalog()
    {
        var english = SourceSet.Read(new Repository(Product), c => c == SystemVerb.Component, new Findings()).CatalogsOf(SystemVerb.Component)
            .ToDictionary(c => c.Area, c => c.Messages.ToDictionary(m => m.Name, m => m.Variants[0].Text.Raw));

        const string own = "Flatpak";
        var shared = english["AppStream"].Where(m => !m.Key.StartsWith(own, StringComparison.Ordinal)).ToDictionary();
        Assert.Equal(shared, TextsOf(Metainfo));
        // The Flatpak's file has the same texts but for those of its own.
        foreach (var (name, text) in english["AppStream"].Except(shared)) shared[name[own.Length..]] = text;
        Assert.Equal(shared, TextsOf(FlatpakMetainfo));

        using var reader = XmlReader.Create(Path.Combine(Product, Policy), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var texts = new Dictionary<string, string>();
        foreach (var action in XDocument.Load(reader).Descendants("action"))
        {
            string name = action.Attribute("id")!.Value.Split('.')[^1];
            name = char.ToUpperInvariant(name[0]) + name[1..];
            texts.Add(name + "Description", action.Element("description")!.Value);
            string question = action.Element("message")!.Value;
            Assert.EndsWith(Tail, question, StringComparison.Ordinal);
            texts.Add(name + "Message", question[..^Tail.Length]);
        }
        Assert.Equal(english["Policy"], texts);

        // The scanner counts nothing in these files, because the tool compares them.
        Assert.Equal([FlatpakMetainfo, Metainfo, Policy], PositionsFile.Read(new Repository(Product), new Findings()).Templates.Files);

        static Dictionary<string, string> TextsOf(string file)
        {
            var metainfo = XDocument.Load(Path.Combine(Product, file)).Root!;
            var texts = new Dictionary<string, string> { ["Summary"] = OnOneLine(metainfo.Element("summary")!) };
            foreach (var (element, name) in new[] { ("p", "Paragraph"), ("li", "Item"), ("caption", "Caption") })
                foreach (var (i, found) in metainfo.Descendants(element).Index()) texts.Add($"{name}{i + 1}", OnOneLine(found));
            if (metainfo.Descendants("keyword").Any()) texts.Add("Keywords", string.Join(';', metainfo.Descendants("keyword").Select(OnOneLine)));
            return texts;
        }

        static string OnOneLine(XElement element) => string.Join(' ', element.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Flatpak_menu_entry_takes_its_texts_from_the_catalog()
    {
        Assert.Equal(0, FixtureRepository.Run("system", "--root", Product, "--kind", "desktop-entry", "--out", _files.Full("obj"), "--english-only").ExitCode);
        string entry = File.ReadAllText(Path.Combine(Product, "eng", "flatpak", "eu.filecat.FileCat.desktop")).ReplaceLineEndings("\n");

        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "baseline", "eu.filecat.FileCat.desktop")),
            entry.Replace("\n@TEXTS@\n", "\n" + File.ReadAllText(_files.Full("obj/desktop-entry.lines")), StringComparison.Ordinal));
    }

    [Fact]
    public void Generated_file_is_the_template_when_every_text_is_that_of_its_message()
    {
        foreach (var (kind, template) in new[] { ("appstream", Metainfo), ("appstream-flatpak", FlatpakMetainfo), ("polkit", Policy) })
        {
            string text = File.ReadAllText(_files.Full(template));
            // A checkout on Windows can have CR LF line ends; an installed file has none.
            _files.Write(template, Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n")));

            var run = Run(kind);

            Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
            Assert.Equal(text, File.ReadAllText(_files.Full("obj/" + Path.GetFileName(template))));
        }
    }

    [Theory]
    [InlineData("appstream", Metainfo, "A file manager for tests", "A file manager", "System.AppStream.Summary")]
    [InlineData("appstream", Metainfo, "has two lines", "has two  long lines", "System.AppStream.Paragraph1")]
    [InlineData("appstream", Metainfo, "</ul>", "<li>A third item</li></ul>", "AppStream.Item3")]
    [InlineData("appstream", Metainfo, "<keyword>folders</keyword>", "", "System.AppStream.Keywords")]
    [InlineData("appstream", Metainfo, "<li>The second item of the list</li>", "", "System.AppStream.Item2")]
    [InlineData("appstream-flatpak", FlatpakMetainfo, "A file manager for tests", "A file manager", "System.AppStream.Summary")]
    [InlineData("appstream-flatpak", FlatpakMetainfo, "of the Flatpak is its own", "stands before a list", "System.AppStream.FlatpakParagraph2")]
    [InlineData("appstream-flatpak", FlatpakMetainfo, "<p>The second paragraph of the Flatpak is its own.</p>", "", "System.AppStream.FlatpakParagraph2")]
    [InlineData("polkit", Policy, "look-up", "look-down", "Policy.LookDownMessage")]
    [InlineData("polkit", Policy, "to look at", "to change", "System.Policy.LookUpMessage")]
    [InlineData("polkit", Policy, "$(filecat.changes)", "", "does not end in " + Tail)]
    [InlineData("polkit", Policy, "</action>", "</actions>", "action")]
    // Polkit keeps the last piece of a text alone, and its XML reader begins a new one at an entity and at a line end.
    [InlineData("polkit", Policy, "this object?", "this &#111;bject?", "not one piece of text")]
    public void A_template_with_another_text_than_the_catalog_gives_no_file(string kind, string template, string old, string replacement, string says)
    {
        _files.Change(template, old, replacement);

        var run = Run(kind);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains(run.Findings, f => f.Rule == Generated.Rule && f.Message.Contains(says, StringComparison.Ordinal));
        Assert.False(Directory.Exists(_files.Full("obj")));
    }

    [Fact]
    public void A_missing_message_or_file_gives_no_file()
    {
        Messages("DesktopEntry", """ "GenericName": { "text": "File Manager", "role": "system", "note": "What it is." } """);
        Assert.Contains(Failed("desktop-entry"), f => f.Message == "the message DesktopEntry.Comment is missing");
        Assert.Contains(Failed("winget"), f => f.File == $"{Folder}/Winget.messages.json" && f.Message == "the file is missing");
        File.Delete(_files.Full(Policy));
        Assert.Contains(Failed("polkit"), f => f.File == Policy && f.Message == "the file is missing");

        Messages("DesktopEntry", """
            "GenericName": { "text": "File Manager", "role": "system", "note": "What it is." },
            "Comment": { "text": "A comment has\none line in this file.", "role": "system" }
            """);
        Assert.Equal("V-02", Assert.Single(Failed("desktop-entry")).Rule);

        IReadOnlyList<ReportedFinding> Failed(string kind)
        {
            var run = Run(kind);
            Assert.Equal(1, run.ExitCode);
            Assert.False(Directory.Exists(_files.Full("obj")));
            return run.Findings;
        }
    }

    [Fact]
    public void Templates_in_the_repository_are_not_written()
    {
        Messages("DesktopEntry", """
            "GenericName": { "text": "File \\ Manager", "role": "system", "note": "What it is." },
            "Comment": { "text": "A file manager for tests", "role": "system" }
            """);
        Messages("Winget", """
            "ShortDescription": { "text": "It's a file manager: for tests", "role": "system" },
            "Description": { "text": "A description that is longer than one line of the manifest, which the tool breaks between its words.", "role": "system" },
            "Tags": { "text": "file-manager;tests", "role": "keywords", "note": "Search words." }
            """);
        var before = Snapshot();

        foreach (string kind in new[] { "desktop-entry", "appstream", "appstream-flatpak", "polkit", "winget" }) Assert.Equal(0, Run(kind).ExitCode);

        Assert.Equal(before, Snapshot());
        Assert.Equal("GenericName=File \\\\ Manager\nComment=A file manager for tests\n", File.ReadAllText(_files.Full("obj/desktop-entry.lines")));
        Assert.Equal("""
            ShortDescription: 'It''s a file manager: for tests'
            Description: |-
              A description that is longer than one line of the manifest, which the tool breaks
              between its words.
            Tags:
              - file-manager
              - tests

            """.ReplaceLineEndings("\n"), File.ReadAllText(_files.Full("obj/winget.en-US.yaml")));

        Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(_files.Root, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(_files.Full("obj"), StringComparison.Ordinal)).ToDictionary(f => f, f => $"{File.GetLastWriteTimeUtc(f):O} {Convert.ToHexString(File.ReadAllBytes(f))}");
    }

    [Fact]
    public void Policy_keeps_each_message_in_one_text_node()
    {
        var questions = GeneratedPolicy().Descendants("message").ToList();

        Assert.NotEmpty(questions);
        Assert.All(questions, q => Assert.Equal(XmlNodeType.Text, Assert.Single(q.Nodes()).NodeType));
        // One piece for an XML reader that reports its text as it comes: nothing in it is written as an entity.
        Assert.All(questions, q => Assert.DoesNotContain('&', q.ToString()));
    }

    [Fact]
    public void Policy_messages_end_with_the_four_variables_in_every_language()
    {
        var questions = GeneratedPolicy().Descendants("message").Select(q => q.Value).ToList();

        Assert.NotEmpty(questions);
        Assert.All(questions, q => Assert.EndsWith(Tail, q, StringComparison.Ordinal));
        Assert.All(questions, q => Assert.DoesNotContain("$(", q[..^Tail.Length], StringComparison.Ordinal));
    }

    [Fact]
    public void Policy_limits_only_the_catalog_question()
    {
        // A letter with an accent takes two bytes, so that 98 characters are 100 bytes.
        string longest = "Allow FileCat to " + new string('x', 78) + "éé?", description = longest + longest;
        Assert.Equal((98, 100), (longest.Length, Encoding.UTF8.GetByteCount(longest)));
        Questions(longest, description);

        var run = Run("polkit");

        Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        using (var reader = XmlReader.Create(_files.Full("obj/org.filecat.permissions.policy"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }))
            Assert.Equal(longest + Tail, XDocument.Load(reader).Descendants("message").Single().Value);

        Questions(longest.Replace("éé?", "éxé?"), description);
        run = Run("polkit");
        Assert.Equal(1, run.ExitCode);
        Assert.Equal(("V-09", "System.Policy.LookUpMessage: the question takes 101 bytes in UTF-8; the most is 100"), Assert.Single(run.Findings.Select(f => (f.Rule, f.Message))));

        // The same in a translation that nobody has looked at yet.
        Questions(longest, description);
        _files.Draft("cs", "System.Policy.LookUpMessage", new string('č', 49) + "?");
        Assert.DoesNotContain(Validate(), f => f.Rule == "V-09");
        _files.Draft("cs", "System.Policy.LookUpMessage", new string('č', 50) + "?");
        Assert.Equal(("V-09", "error"), Assert.Single(Validate().Where(f => f.Rule == "V-09").Select(f => (f.Rule, f.Level))));

        IReadOnlyList<ReportedFinding> Validate() => FixtureRepository.Run("validate", "--root", _files.Root).Findings;
    }

    [Theory]
    [InlineData("system")]
    [InlineData("system", "--kind", "desktop-entry")]
    [InlineData("system", "--out", "obj")]
    [InlineData("system", "--kind", "infoplist", "--out", "obj")]
    [InlineData("system", "--kind", "polkit", "--out", "obj", "stray")]
    public void Another_kind_or_a_missing_option_is_wrong_usage(params string[] arguments) =>
        Assert.Equal(2, FixtureRepository.Run([.. arguments, "--root", _files.Root]).ExitCode);

    /// <summary>The policy that the product's packages install.</summary>
    private XElement GeneratedPolicy()
    {
        Assert.Equal(0, FixtureRepository.Run("system", "--root", Product, "--kind", "polkit", "--out", _files.Full("obj")).ExitCode);
        using var reader = XmlReader.Create(_files.Full("obj/org.filecat.permissions.policy"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        return XDocument.Load(reader).Root!;
    }
}
