namespace FileCat.Localization.Tests.Support;

/// <summary>Finds the program of another test project, in the output layout of its project or of the artifacts folder.</summary>
internal static class ProjectOutput
{
    internal static string Probe => Resolve("FileCat.Localization.Probe");

    private static string Resolve(string project)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        string path;
        if (output.Parent?.Name == "FileCat.Localization.Tests" && output.Parent.Parent?.Name == "bin")
        {
            path = Path.Join(output.Parent.Parent.FullName, project, output.Name, project + ".dll");
        }
        else
        {
            var checkout = output;
            while (checkout is not null && !File.Exists(Path.Join(checkout.FullName, "FileCat.slnx")))
                checkout = checkout.Parent;
            if (checkout is null) throw new IOException("The test checkout was not found.");
            path = Path.Join(checkout.FullName, "tests", project, "bin",
                output.Parent?.Name ?? throw new IOException("The test configuration is unavailable."),
                "net10.0", project + ".dll");
        }
        return File.Exists(path) ? path :
            throw new FileNotFoundException("Build the referenced test project with this suite.", path);
    }
}
