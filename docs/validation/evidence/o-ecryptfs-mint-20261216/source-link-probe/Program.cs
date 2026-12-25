using FileCat.Core.State;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
if (args.Length != 2) throw new ArgumentException("Expected mounted state directory and source symlink");
string state = args[0];
string source = args[1];
string target = new FileInfo(source).LinkTarget ?? throw new IOException("Expected source symlink");
if (!Path.IsPathFullyQualified(target)) throw new IOException("Expected absolute source target");

using var binding = LinuxEcryptfsStateBinding.TryOpen(state)
    ?? throw new IOException("Native ecryptfs binding was not admitted");
binding.Verify(state);
Console.WriteLine("native-source-link-admission=passed");

string old = source + ".filecat-qa-held";
if (File.Exists(old) || Directory.Exists(old)) throw new IOException("QA held-link name already exists");
string falseLower = "/tmp/FileCatMintFalseLower20261216";
Directory.CreateDirectory(falseLower);
File.SetUnixFileMode(falseLower, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

CheckReplacement(falseLower, "different-target");
CheckReplacement(target, "same-target-new-link");
binding.Verify(state);
Console.WriteLine("native-source-link-restoration=passed");
Directory.Delete(falseLower);

void CheckReplacement(string replacementTarget, string label)
{
    Run("mv", "-T", "--", source, old);
    try
    {
        Run("ln", "-s", "--", replacementTarget, source);
        try
        {
            binding.Verify(state);
            throw new Exception($"{label}: stale binding was admitted");
        }
        catch (IOException)
        {
            Console.WriteLine($"native-source-link-{label}-refusal=passed");
        }
    }
    finally
    {
        Run("rm", "-f", "--", source);
        Run("mv", "-T", "--", old, source);
    }
    binding.Verify(state);
}

static void Run(string file, params string[] arguments)
{
    var info = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false };
    foreach (string argument in arguments) info.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException($"Could not start {file}");
    process.WaitForExit();
    if (process.ExitCode != 0) throw new IOException($"{file} exited {process.ExitCode}");
}
