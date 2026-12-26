extern alias tool;

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests.Support;

/// <summary>What one call of the tool returned and printed.</summary>
internal sealed record ToolRun(int ExitCode, IReadOnlyList<string> Output, string Error)
{
    public IReadOnlyList<ReportedFinding> Findings { get; } = [.. Output.Select(ReportedFinding.Parse).OfType<ReportedFinding>()];
}

/// <summary>A finding read back from the line that the tool printed.</summary>
internal sealed partial record ReportedFinding(string File, int Line, int Column, string Level, string Rule, string Message)
{
    public static ReportedFinding? Parse(string line) => Form.Match(line) is { Success: true } match
        ? new(match.Groups[1].Value, int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value), match.Groups[4].Value, match.Groups[5].Value, match.Groups[6].Value)
        : null;

    [GeneratedRegex(@"^([^()]+)\((\d+),(\d+)\): (error|warning|note) ([A-Z0-9-]+): (.+)$")]
    private static partial Regex Form { get; }
}

/// <summary>A copy of <c>Fixtures/repository</c> in a temporary folder. It passes every rule until a test changes it.</summary>
internal sealed class FixtureRepository : IDisposable
{
    public const string Languages = "lang/languages.json";
    public const string KeyNames = "lang/keynames.json";
    public const string Every = "src/FileCat.Core/Messages/Every.messages.json";

    /// <summary>The catalog that <see cref="WriteMessages"/> writes.</summary>
    public const string Sample = "src/FileCat.Core/Messages/Sample.messages.json";

    public FixtureRepository()
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "repository");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(Root, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("filecat-l10n-tests-").FullName;

    public string Full(string path) => Path.Combine(Root, path);

    public void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")));

    public void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(path))!);
        File.WriteAllBytes(Full(path), bytes);
    }

    /// <summary>Replaces a text that stands in the file once, and returns the line it stood in.</summary>
    public int Change(string path, string old, string replacement)
    {
        string text = File.ReadAllText(Full(path));
        int at = text.IndexOf(old, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == text.LastIndexOf(old, StringComparison.Ordinal), $"“{old}” does not stand in {path} once.");
        Write(path, text[..at] + replacement + text[(at + old.Length)..]);
        return text.AsSpan(0, at).Count('\n') + 1;
    }

    /// <summary>Registers Welsh, whose whole numbers reach all six plural categories.</summary>
    public void AddWelsh() => Change(Languages, "    { \"id\": \"qps-ploc\"", """
            { "id": "cy", "name": "Welsh", "endonym": "Cymraeg", "direction": "ltr", "script": "Latn",
              "plural": ["zero", "one", "two", "few", "many", "other"], "pluralRule": "cy",
              "poPluralForms": "nplurals=6; plural=(n == 0) ? 0 : (n == 1) ? 1 : (n == 2) ? 2 : (n == 3) ? 3 : (n == 6) ? 4 : 5;",
              "state": "preview", "enabled": false, "match": ["cy"], "keyNames": "en", "accessKeys": "letter",
              "typedLetters": "abcdefghijklmnopqrstuvwxyz", "windows": "cy-GB", "posix": ["cy"], "apple": "cy" },
            { "id": "qps-ploc"
        """);

    /// <summary>Takes away the catalogs of the fixture, so that a test can count its own messages.</summary>
    public void RemoveCatalogs()
    {
        foreach (string file in Directory.EnumerateFiles(Root, "*" + Repository.CatalogEnding, SearchOption.AllDirectories)) File.Delete(file);
    }

    /// <summary>Writes the messages of an area; each starts in a line of its own, the first in line 5.</summary>
    public string WriteMessages(string messages, string component = "FileCat.Core", string folder = "src/FileCat.Core/Messages", string area = "Sample")
    {
        string path = $"{folder}/{area}.messages.json";
        Write(path, $$"""
            {
              "component": "{{component}}",
              "area": "{{area}}",
              "messages": {
            {{messages}}
              }
            }

            """);
        return path;
    }

    /// <summary>Lets people choose a language that the fixture's registration list has switched off.</summary>
    public void Enable(string language) => Change(Languages, $"\"enabled\": false, \"match\": [\"{language}\"", $"\"enabled\": true, \"match\": [\"{language}\"");

    /// <summary>Gives a message of any component a draft in a language, whose files <c>sync</c> makes when there are none yet.</summary>
    /// <param name="id">The message's ID, such as <c>Native.Sample.Title</c>.</param>
    public void Draft(string language, string id, string text)
    {
        string[] names = id.Split('.');
        string path = TranslationFile.PathOf(language, "FileCat." + names[0], names[1]);
        if (!File.Exists(Full(path)))
        {
            var run = Run("sync", "--root", Root);
            Assert.True(run.ExitCode == 0, string.Join('\n', run.Output) + run.Error);
        }
        var file = PoReader.Read(SourceText.Of(path, File.ReadAllBytes(Full(path)), new Findings())!, new Findings())!;
        Assert.Contains(file.Entries, e => e.Id == id);
        Write(path, PoWriter.Write(file with { Entries = [.. file.Entries.Select(e => e.Id == id ? e with { Texts = [text], Flags = [PoEntry.Fuzzy, .. e.Flags.Where(f => f != PoEntry.Fuzzy)] } : e)] }));
    }

    /// <summary>Adds the catalogs of <c>FileCat.Core</c> with the units and the lists, as the product has them.</summary>
    public void AddUnitsAndLists()
    {
        const string messages = "src/FileCat.Core/Messages";
        foreach (string file in new[] { "Units.messages.json", "Lists.messages.json" })
            Write($"{messages}/{file}", File.ReadAllBytes(Path.Combine(Repository.FindRoot(AppContext.BaseDirectory)!, messages, file)));
    }

    /// <summary>Writes the glossary with names that stay as they are and with terms, each made by <see cref="Term"/>.</summary>
    public void WriteGlossary(string[] names, params string[] terms) => Write("lang/glossary.json", $$"""
        {
          "version": 1,
          "stemCut": { "cs": 2, "de": 2, "es": 2, "fr": 2, "pl": 2, "pt-BR": 2, "sk": 2, "uk": 2, "ru": 2, "zh-Hans": 0, "he": 1 },
          "doNotTranslate": [{{string.Join(", ", names.Select(n => $$"""{ "term": "{{n}}", "kind": "format" }"""))}}],
          "terms": [{{string.Join(",\n", terms)}}]
        }

        """);

    /// <summary>A term with forms, each written <c>language: { … }</c>.</summary>
    public static string Term(string id, string english, string forms, string fields = "") =>
        $$"""{ "id": "{{id}}", "en": "{{english}}", "pos": "noun", "note": "A term of a test.", {{fields}} "forms": { {{forms}} } }""";

    /// <summary>Makes a commit of everything, as the remote's <c>main</c>.</summary>
    public void Commit()
    {
        Git("init", "-q");
        Git("add", "-A");
        Git("commit", "-q", "-m", "State");
        Git("update-ref", "refs/remotes/origin/main", "HEAD");

        void Git(params string[] arguments)
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", .. arguments])
                { WorkingDirectory = Root, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            string errors = git.StandardError.ReadToEnd();
            git.WaitForExit();
            Assert.True(git.ExitCode == 0, errors);
        }
    }

    public static ToolRun Run(params string[] arguments)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        int exitCode = ToolMain.Run(arguments, output, error);
        return new ToolRun(exitCode, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries), error.ToString());
    }

    public ToolRun Validate(params string[] options) => Run(["validate", "--root", Root, .. options]);

    /// <summary>What <c>validate</c> finds while a text of a file is replaced by another, and the line that the text stands in.</summary>
    public (IReadOnlyList<ReportedFinding> Findings, int Line) Try(string path, string old, string replacement)
    {
        byte[] good = File.ReadAllBytes(Full(path));
        int line = Change(path, old, replacement);
        var findings = Validate().Findings;
        Write(path, good);
        return (findings, line);
    }

    public void Dispose()
    {
        // Git writes its objects as read-only files, which Windows does not delete.
        if (Directory.Exists(Full(".git")))
            foreach (string file in Directory.EnumerateFiles(Full(".git"), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(Root, recursive: true);
    }
}
