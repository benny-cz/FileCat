using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FileCat.Localization.Tool;

/// <summary>What the verbs ask git about the repository.</summary>
internal sealed class Git(Repository repository)
{
    private const string Mains = "refs/remotes/*/main";

    /// <summary>The newest commit that the branch has in common with the <c>main</c> of a remote.</summary>
    /// <exception cref="ToolFailure">There is no git, no repository or no <c>main</c> of a remote.</exception>
    public string MergeBase()
    {
        const string problem = "the merge base with main is unknown";
        string[] mains = Run(problem, "for-each-ref", "--format=%(refname)", Mains).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] bases = [.. mains.Select(m => Run(problem, "merge-base", "HEAD", m).Trim()).Distinct(StringComparer.Ordinal)];
        return bases switch
        {
            [] => throw new ToolFailure($"{problem}: there is no {Mains}"),
            [var only] => only,
            // A second remote can be a mirror that is behind.
            _ => bases.MinBy(b => int.Parse(Run(problem, "rev-list", "--count", $"{b}..HEAD"), CultureInfo.InvariantCulture))!,
        };
    }

    /// <summary>The full name of the commit that is checked out.</summary>
    public string Head() => Run("the present commit is unknown", "rev-parse", "--verify", "HEAD").Trim();

    /// <summary>The files of the working tree that differ from a commit, with those that git does not know yet.</summary>
    public IReadOnlyList<string> Changed(string since)
    {
        const string problem = "the changed files are unknown";
        return [.. Lines(Run(problem, "diff", "--name-only", "-z", since)).Concat(Lines(Run(problem, "ls-files", "--others", "--exclude-standard", "-z")))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Some files as a commit holds them. A file that the commit does not have is not among them.</summary>
    public IReadOnlyList<(string Path, string Text)> Files(string commit, IReadOnlyList<string> paths)
    {
        string problem = $"the files of {commit} cannot be read";
        string id = Run(problem, "rev-parse", "--verify", "--end-of-options", commit + "^{commit}").Trim();
        // Git answers each name with a line "<object> blob <size>", the file and a line end, or with a line that ends in "missing".
        ReadOnlySpan<byte> output = Run(problem, string.Concat(paths.Select(p => $"{id}:{p}\n")), ["cat-file", "--batch"]);
        var files = new List<(string, string)>();
        foreach (string path in paths)
        {
            int end = output.IndexOf((byte)'\n');
            string answer = Encoding.UTF8.GetString(output[..end]);
            output = output[(end + 1)..];
            if (answer.Split(' ') is not [_, "blob", var size]) continue;
            int length = int.Parse(size, CultureInfo.InvariantCulture);
            files.Add((path, Encoding.UTF8.GetString(output[..length]).TrimStart('\uFEFF')));
            output = output[(length + 1)..];
        }
        return files;
    }

    private static string[] Lines(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private string Run(string problem, params string[] arguments) => Encoding.UTF8.GetString(Run(problem, "", arguments));

    private byte[] Run(string problem, string input, string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = repository.Root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8,
        };
        try
        {
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = new MemoryStream();
            var reading = process.StandardOutput.BaseStream.CopyToAsync(output); // git answers while it is still asked
            process.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(input));
            process.StandardInput.Close();
            reading.GetAwaiter().GetResult();
            process.WaitForExit();
            return process.ExitCode == 0 ? output.ToArray() : throw new ToolFailure($"{problem}: {error.GetAwaiter().GetResult().Trim()}");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new ToolFailure($"{problem}: git cannot be started");
        }
    }
}
