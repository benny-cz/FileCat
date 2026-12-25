using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Core.Tests;

/// <summary>
/// What kind of failure an exception is, as a value (rule T-17 of <c>CONVERSION_RULES.md</c> §5 and §4.8 of the
/// localization plan). The numbers and words are those that FileCat had when the kinds were strings.
/// </summary>
public sealed class ErrorClassTests
{
    private static readonly Dictionary<int, string> WindowsCodes = Table(
        "sharing 32 33 1224", "diskfull 39 112", "quota 1295", "access 5", "notfound 2 3", "toolong 206 111", "privilege 1314", "writeprotect 19",
        "badname 123 161", "blocked 225 226", "policy 1260 4551", "device 21 55 1167", "offline 53 59 64 67 121 1222 1231 1232", "hardware 483 1117",
        "cloud 362 389 395 396 397", "unsupported 50", "exists 80 183", "encryption 6000", "crossdevice 17");

    private static readonly Dictionary<int, string> UnixNumbers = Table(
        "access 1 13", "notfound 2", "hardware 5", "device 6 19", "sharing 16 26", "exists 17", "crossdevice 18", "diskfull 28", "writeprotect 30",
        OperatingSystem.IsMacOS() ? "toolong 63" : "toolong 36", OperatingSystem.IsMacOS() ? "quota 69" : "quota 122",
        OperatingSystem.IsMacOS() ? "unsupported 45 102" : "unsupported 95",
        OperatingSystem.IsMacOS() ? "offline 50 51 54 57 60 64 65 70" : "offline 100 101 104 107 110 112 113 116");

    [Fact]
    public void Producer_sets_the_value()
    {
        for (int code = 0; code < 0x10000; code++)
        {
            string words = WindowsCodes.GetValueOrDefault(code, "io");
            var kind = ErrorText.Classify(new IOException("x", unchecked((int)0x80070000) | code));
            Assert.True(kind.Token() == words, $"Windows error {code} is {kind}, not {words}.");
        }
        for (int number = 0; number < 200; number++)
        {
            string words = UnixNumbers.GetValueOrDefault(number, "io");
            var kind = ErrorText.ClassifyErrno(number);
            Assert.True(kind.Token() == words, $"errno {number} is {kind}, not {words}.");
        }
        Assert.Equal(ErrorClass.Access, ErrorText.Classify(new UnauthorizedAccessException()));
        Assert.Equal(ErrorClass.NotFound, ErrorText.Classify(new FileNotFoundException()));
        Assert.Equal(ErrorClass.NotFound, ErrorText.Classify(new DirectoryNotFoundException()));
    }

    /// <summary>A transfer counts what was refused by its cause, and a lock that ends soon is waited for without a question.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public async Task Consumer_decides_by_the_value(string language)
    {
        using var scope = Loc.UseForTest(language);

        var counted = new Job(new JobRequest { Kind = JobKind.Copy }, LocalizedText.Rendered("Copy"), "local", [], []);
        foreach (var kind in Enum.GetValues<ErrorClass>())
            counted.AddIssue(new JobIssue(IssueSeverity.Error, "item", LocalizedText.Rendered("It failed."), StepOutcome.Failed) { Cause = kind.Token() });
        Assert.Equal(1, counted.AccessIssueCount);

        var (attempts, asked) = await DeleteAsync(failures: 1, code: 32);
        Assert.Equal((2, 0), (attempts, asked));
        (attempts, asked) = await DeleteAsync(failures: 1, code: 19);
        Assert.Equal((1, 1), (attempts, asked));
    }

    /// <summary>Deletes a file that the system refuses for a while. Every question is answered with Skip.</summary>
    private static async Task<(int Attempts, int Asked)> DeleteAsync(int failures, int code)
    {
        using var root = new TempDir();
        string file = root.File("held.txt");
        var operations = new Refusing(failures, code);
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var manager = new JobManager(operations, providers, Path.Combine(root.Path, "journal"));
        int asked = 0;
        manager.DecisionRequested += decision =>
        {
            Interlocked.Increment(ref asked);
            decision.Resolve(new Decision(DecisionAction.Skip));
        };

        var job = manager.Submit(new JobRequest { Kind = JobKind.Delete, Sources = [ItemRef.ForFileSystemPath(file, EntryKind.File)] });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!job.State.IsFinished()) await Task.Delay(10, timeout.Token);

        Assert.Equal(asked > 0, File.Exists(file));
        return (operations.Attempts, asked);
    }

    private static Dictionary<int, string> Table(params string[] rows) =>
        rows.Select(row => row.Split(' ')).SelectMany(row => row.Skip(1).Select(number => (Number: int.Parse(number, null), Words: row[0])))
            .ToDictionary(pair => pair.Number, pair => pair.Words);

    private sealed class Refusing(int failures, int code) : PortableFileOperations
    {
        public int Attempts;

        public override void DeleteFile(string path)
        {
            if (Interlocked.Increment(ref Attempts) <= failures) throw new IOException("The system refuses.", unchecked((int)0x80070000) | code);
            base.DeleteFile(path);
        }
    }
}
