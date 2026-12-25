using System.Diagnostics;
using System.Text;
using FileCat.Archives.Cab;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>Machine-local CAB interoperability lanes; the generated packages never enter the repository.</summary>
public sealed class CabLocalLaneTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void An_IExpress_package_lists_its_cabinet_and_reads_its_files()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() &&
            Environment.GetEnvironmentVariable("FILECAT_CAB_IEXPRESS") == "1",
            "Requires the opt-in Windows IExpress lane.");

        using var work = new TempDir();
        string source = work.Dir("source");
        string output = work.Dir("output");
        byte[] alpha = "FileCat IExpress alpha\n"u8.ToArray();
        byte[] beta = [0, 1, 2, 254, 255];
        File.WriteAllBytes(Path.Combine(source, "alpha.txt"), alpha);
        File.WriteAllBytes(Path.Combine(source, "beta.bin"), beta);
        string package = Path.Combine(output, "package.exe");
        string directive = Path.Combine(work.Path, "package.sed");
        File.WriteAllText(directive, $"""
            [Version]
            Class=IEXPRESS
            SEDVersion=3
            [Options]
            PackagePurpose=InstallApp
            ShowInstallProgramWindow=0
            HideExtractAnimation=1
            UseLongFileName=1
            InsideCompressed=0
            CAB_FixedSize=0
            CAB_ResvCodeSigning=0
            RebootMode=N
            InstallPrompt=%InstallPrompt%
            DisplayLicense=%DisplayLicense%
            FinishMessage=%FinishMessage%
            TargetName=%TargetName%
            FriendlyName=%FriendlyName%
            AppLaunched=%AppLaunched%
            PostInstallCmd=%PostInstallCmd%
            AdminQuietInstCmd=%AdminQuietInstCmd%
            UserQuietInstCmd=%UserQuietInstCmd%
            SourceFiles=SourceFiles
            [Strings]
            InstallPrompt=
            DisplayLicense=
            FinishMessage=
            TargetName={package}
            FriendlyName=FileCat CAB IExpress test
            AppLaunched=cmd.exe /c echo probe
            PostInstallCmd=<None>
            AdminQuietInstCmd=
            UserQuietInstCmd=
            FILE0="alpha.txt"
            FILE1="beta.bin"
            [SourceFiles]
            SourceFiles0={source}\
            [SourceFiles0]
            %FILE0%=
            %FILE1%=
            """ + "\n", Encoding.ASCII);

        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "iexpress.exe");
        Assert.True(File.Exists(executable), "This Windows host has no IExpress executable.");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        process.StartInfo.ArgumentList.Add("/N");
        process.StartInfo.ArgumentList.Add("/Q");
        process.StartInfo.ArgumentList.Add(directive);
        Assert.True(process.Start());
        try
        {
            Assert.True(process.WaitForExit(30_000), "IExpress did not finish within 30 seconds.");
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        Assert.True(File.Exists(package), "IExpress produced no package.");

        using var host = EmbeddedCabinetHostReader.Open(package, null, Ct, allowCabSiblings: false);
        var warnings = new List<string>();
        var cabinet = Assert.Single(host.List(warning => warnings.Add(warning), Ct));
        Assert.Empty(warnings);
        Assert.Equal("RCDATA-CABINET-1033.cab", cabinet.Path);
        using var content = host.Open(0, Ct);
        using var bytes = new MemoryStream();
        content.CopyTo(bytes);
        using var reader = CabReader.Open("iexpress.cab", new CabMemoryFiles(bytes.ToArray()), Ct);
        var members = reader.List(warning => warnings.Add(warning), Ct).ToArray();
        Assert.Empty(warnings);
        Assert.Equal(["alpha.txt", "beta.bin"], members.Select(member => member.Path));
        Assert.Equal(alpha, Read(0));
        Assert.Equal(beta, Read(1));

        byte[] Read(int index)
        {
            using var stream = reader.Open(index, Ct);
            using var result = new MemoryStream();
            stream.CopyTo(result);
            return result.ToArray();
        }
    }
}
