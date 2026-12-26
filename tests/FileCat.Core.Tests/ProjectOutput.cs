namespace FileCat.Core.Tests;

/// <summary>Find a referenced test executable in either MSBuild's project or artifacts output layout.</summary>
internal static class ProjectOutput
{
    internal static string WorkerProbe => Resolve("FileCat.WorkerProbe");
    internal static string CrashHarness => Resolve("FileCat.CoreCrashHarness");

    private static string Resolve(string project)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        string path;
        if (output.Parent?.Name == "FileCat.Core.Tests" && output.Parent.Parent?.Name == "bin")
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
