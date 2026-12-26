extern alias tool;

using tool::FileCat.Localization.Tool;

namespace FileCat.Localization.Tests;

/// <summary>A person's own labels of commands (<c>CommandLabelFile</c>), which are no translation.</summary>
public sealed class OwnLabelsTests
{
    /// <summary>No worker, helper or terminal words anything with a file of the settings, and no record or payload holds such a text.</summary>
    [Fact]
    public void Only_the_desktop_application_reads_them()
    {
        string root = Repository.FindRoot(AppContext.BaseDirectory) ?? throw new InvalidOperationException("The tests run outside the repository.");
        string[] readers = [.. Directory.EnumerateDirectories(Path.Combine(root, "src"))
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Where(file => !Path.GetRelativePath(project, file).StartsWith("obj", StringComparison.Ordinal)))
            .Where(file => File.ReadAllText(file).Contains("CommandLabelFile.Read(", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))];
        Assert.Equal(["src/FileCat.App/Services/AppServices.cs"], readers);
    }
}
