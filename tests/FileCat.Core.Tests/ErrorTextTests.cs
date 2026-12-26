using System.ComponentModel;
using System.Reflection;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Tests;

namespace FileCat.Core.Tests;

/// <summary>What an exception says to people (§4.8 of <c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c>).</summary>
public sealed class ErrorTextTests
{
    [Fact]
    public void Own_exception_shows_its_own_text_and_nothing_else()
    {
        using var scope = Loc.UseForTest("qps-ploc");
        var text = ErrorsMsg.WindowsErrorText(5);
        var own = Fault.New<IOException>(text, new IOException("The system's message."));

        Assert.Same(text, ErrorText.ForPeople(own));
        Assert.Same(text, ErrorText.ForPeople(new AggregateException(own)));
        Assert.Same(text, ErrorText.ForPeople(new TargetInvocationException("Exception has been thrown by the target of an invocation.", own)));
        Assert.StartsWith("[", ErrorText.ForPeople(own).ToString(), StringComparison.Ordinal);
        Assert.Equal("Windows error 5", ErrorText.ForPeople(own).ToEnglish());
    }

    // The sentence for each kind of failure, a Windows error of that kind, and an errno of it on Linux and on macOS where there is one.
    private static readonly (ErrorClass Kind, string Sentence, int Windows, int Linux, int Mac)[] Kinds =
    [
        (ErrorClass.Access, "Access was denied", 5, 13, 13),
        (ErrorClass.NotFound, "The item was not found", 2, 2, 2),
        (ErrorClass.Sharing, "The item is in use by another program", 32, 16, 16),
        (ErrorClass.DiskFull, "There is not enough free space", 112, 28, 28),
        (ErrorClass.Quota, "The disk quota is used up", 1295, 122, 69),
        (ErrorClass.TooLong, "The name or path is too long", 206, 36, 63),
        (ErrorClass.Privilege, "A required privilege is not held", 1314, 0, 0),
        (ErrorClass.WriteProtect, "The medium is write-protected", 19, 30, 30),
        (ErrorClass.BadName, "The name is not valid here", 123, 0, 0),
        (ErrorClass.Blocked, "Windows Security blocked the file", 225, 0, 0),
        (ErrorClass.Policy, "A system policy blocked the action", 1260, 0, 0),
        (ErrorClass.Device, "The device is not ready or was disconnected", 21, 19, 19),
        (ErrorClass.Offline, "The network location is not reachable", 53, 110, 60),
        (ErrorClass.Hardware, "The device reported a hardware error", 1117, 5, 5),
        (ErrorClass.Cloud, "The cloud storage provider is unavailable", 362, 0, 0),
        (ErrorClass.Unsupported, "The operation is not supported here", 50, 95, 45),
        (ErrorClass.Exists, "An item with this name already exists", 80, 17, 17),
        (ErrorClass.Encryption, "The file's encryption could not be kept", 6000, 0, 0),
        (ErrorClass.CrossDevice, "The item is on another volume", 17, 18, 18),
        (ErrorClass.Io, "The operation failed", 31, 9, 9),
    ];

    private static int Windows(int code) => unchecked((int)0x80070000) | code;

    [Fact]
    public void Foreign_exception_shows_class_sentence_system_message_and_code()
    {
        string system = OperatingSystem.IsWindows() ? "Windows error" : "errno";
        Assert.Equal(Enum.GetValues<ErrorClass>(), Kinds.Select(one => one.Kind));
        foreach (var one in Kinds)
        {
            Assert.Equal($"{one.Sentence}. System message: “It said so.” (Windows error {one.Windows}).", ErrorText.ForPeople(new IOException("It said so.", Windows(one.Windows))));
            // A number without the mark of Windows is the C library's on Linux and macOS.
            int errno = OperatingSystem.IsMacOS() ? one.Mac : one.Linux;
            if (!OperatingSystem.IsWindows() && errno != 0)
                Assert.Equal($"{one.Sentence}. System message: “It said so.” (errno {errno}).", ErrorText.ForPeople(new IOException("It said so.", errno)));
            // A failed call of the system keeps its number apart, and the number tells the kind there too.
            int number = OperatingSystem.IsWindows() ? one.Windows : errno;
            if (number != 0) Assert.Equal($"{one.Sentence}. System message: “It said so.” ({system} {number}).", ErrorText.ForPeople(new Win32Exception(number, "It said so.")));
        }

        // The type alone tells the kind, or the exception has no number of the system's.
        foreach (var (sentence, foreign) in new (string, Exception)[]
        {
            ("Access was denied", new UnauthorizedAccessException("It said so.")),
            ("The item was not found", new FileNotFoundException("It said so.")),
            ("The item was not found", new DirectoryNotFoundException("It said so.")),
            ("The operation failed", new InvalidDataException("It said so.")),
            ("The operation failed", new IOException("It said so.")),
            ("The operation failed", new IOException("It said so.", 0)),
        })
            Assert.Equal($"{sentence}. System message: “It said so.” ({foreign.GetType().Name}).", ErrorText.ForPeople(foreign));

        Assert.Equal($"The operation failed. System message: “It said so.” ({system} 1326).", ErrorText.ForPeople(new Win32Exception(1326, "It said so.")));
    }

    [Fact]
    public void Foreign_exception_is_found_inside_the_one_that_holds_it()
    {
        const string shown = "Access was denied. System message: “One of them.” (Windows error 5).";
        var foreign = new IOException("One of them.", Windows(5));
        Assert.Equal(shown, ErrorText.ForPeople(new AggregateException("Several.", foreign)));
        Assert.Equal(shown, ErrorText.ForPeople(new TargetInvocationException("Outside.", new AggregateException(foreign))));

        // Where it cannot be told which of them matters, the exception that holds them speaks for them.
        Assert.Equal("The operation failed. System message: “Several. (One of them.) (Two.)” (AggregateException).",
            ErrorText.ForPeople(new AggregateException("Several.", foreign, new IOException("Two."))));
    }

    [Fact]
    public void Message_that_only_points_at_an_inner_exception_gives_way_to_that_ones()
    {
        // What .NET's TLS stream threw when a server dropped an FTPS upload (E-V08-L1): the user saw its own words.
        var dropped = new IOException("The read operation failed, see inner exception.",
            new IOException("Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host.",
                new System.Net.Sockets.SocketException(10054)));
        static string Shown(string message) => $"The operation failed. System message: “{message}” (IOException).";

        Assert.Equal(Shown("Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host."), ErrorText.ForPeople(dropped));
        Assert.Equal(Shown("The server refused."), ErrorText.ForPeople(new IOException("The server refused.", new IOException("inner"))));
        Assert.Equal(Shown("see inner exception"), ErrorText.ForPeople(new IOException("see inner exception")));
    }

    [Fact]
    public void Empty_foreign_text_uses_the_form_without_it()
    {
        foreach (var one in Kinds)
            foreach (string nothing in new[] { "", " \r\n" })
                Assert.Equal($"{one.Sentence} (Windows error {one.Windows}).", ErrorText.ForPeople(new IOException(nothing, Windows(one.Windows))));
        Assert.Equal("The operation failed (InvalidDataException).", ErrorText.ForPeople(new InvalidDataException("")));
    }

    [Fact]
    public void Foreign_text_is_escaped_shortened_and_isolated()
    {
        using var scope = Loc.UseForTest("en", isolation: true);
        const string before = "Access was denied. System message: “", after = "” (Windows error 5).";
        string Detail(string message)
        {
            string shown = ErrorText.ForPeople(new IOException(message, Windows(5))).ToString();
            Assert.StartsWith(before, shown, StringComparison.Ordinal);
            Assert.EndsWith(after, shown, StringComparison.Ordinal);
            return shown[before.Length..^after.Length];
        }

        // On one line and without its control characters; what turns the direction of the text is written out too.
        string shown = Detail("First line.\r\nSecond" + (char)0x1B + "[31m line" + (char)0x202E + ".");
        Assert.StartsWith("First line. Second", shown, StringComparison.Ordinal);
        Assert.DoesNotContain(shown, c => char.IsControl(c) || c == (char)0x202E);

        // A text of the other direction stands on its own.
        const string hebrew = "הגישה נדחתה";
        Assert.Equal((char)0x2068 + hebrew + (char)0x2069, Detail(hebrew));

        Assert.Equal(new string('a', 255) + "…", Detail(new string('a', 400)));
        Assert.Equal(new string('a', 256), Detail(new string('a', 256)));
    }

    [Fact]
    public void Foreign_text_stays_as_it_is_in_a_sentence_of_the_language()
    {
        using var scope = Loc.UseForTest("qps-ploc");
        var text = ErrorText.ForPeople(new IOException("It said so.", Windows(5)));
        Assert.StartsWith("[", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("“It said so.”", text.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Windows error", text.ToString(), StringComparison.Ordinal);
        Assert.Equal("Access was denied. System message: “It said so.” (Windows error 5).", text.ToEnglish());
    }

    [Fact]
    public void Log_text_of_a_foreign_exception_is_its_own_message()
    {
        string advice = string.Join(" ", Enumerable.Repeat("Open the folder and look for the copy that was kept.", 40));
        foreach (string message in new[] { "The system's message.", advice })
            Assert.Equal(message, Fault.English(new IOException(message, Windows(5))));
    }

    [Fact]
    public void Classify_returns_Io_when_nothing_else_fits()
    {
        Assert.Equal(ErrorClass.Io, ErrorText.Classify(new InvalidDataException("The file is damaged.")));
        Assert.Equal(ErrorClass.Io, ErrorText.Classify(new IOException("It failed.", unchecked((int)0x8007FFFF))));
        Assert.Equal(ErrorClass.Io, ErrorText.ClassifyErrno(0));
    }

    [Fact]
    public void Every_old_token_is_a_member_name_in_lower_case()
    {
        string[] tokens =
        [
            "access", "notfound", "sharing", "diskfull", "quota", "toolong", "privilege", "writeprotect", "badname", "blocked", "policy",
            "device", "offline", "hardware", "cloud", "unsupported", "exists", "encryption", "crossdevice", "io",
        ];
        Assert.Equal(tokens, Enum.GetValues<ErrorClass>().Select(kind => kind.Token()));
    }

    /// <summary>The words of the kinds of failure that FileCat explains itself have not changed.</summary>
    [Fact]
    public void Describe_explains_a_kind()
    {
        var kinds = new Dictionary<int, string>
        {
            [32] = "The item is in use by another program or window", [112] = "There is not enough free space on the destination.",
            [5] = "Access is denied.", [2] = "The item no longer exists", [19] = "The destination is write-protected.",
        };
        foreach (var (code, sentence) in kinds)
            Assert.StartsWith(sentence, ErrorText.Describe(new IOException("The system's message.", Windows(code))), StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_falls_back_to_ForPeople()
    {
        Assert.Equal("The operation failed. System message: “The system's message.” (Windows error 65535).", ErrorText.Describe(new IOException("The system's message.", Windows(0xFFFF))));
        var own = ErrorsMsg.ErrnoText(9);
        Assert.Same(own, ErrorText.Describe(Fault.New<InvalidDataException>(own)));
        // What a wrapper holds has a kind that the wrapper itself has not.
        Assert.Equal("Access was denied. System message: “Inside.” (Windows error 5).", ErrorText.Describe(new AggregateException(new IOException("Inside.", Windows(5)))));
    }

    /// <summary>
    /// The sentences for the kinds of failure that FileCat explains itself. <c>Baseline/error-advice.tsv</c> was written by the
    /// code before they became messages.
    /// </summary>
    [Fact]
    public void Describe_keeps_its_nineteen_sentences()
    {
        // A Windows code for each kind; it is read as one on every system.
        (ErrorClass Kind, int Code)[] codes =
        [
            (ErrorClass.Access, 5), (ErrorClass.NotFound, 2), (ErrorClass.Sharing, 32), (ErrorClass.DiskFull, 112), (ErrorClass.Quota, 1295),
            (ErrorClass.TooLong, 206), (ErrorClass.Privilege, 1314), (ErrorClass.WriteProtect, 19), (ErrorClass.BadName, 123), (ErrorClass.Blocked, 225),
            (ErrorClass.Policy, 1260), (ErrorClass.Device, 21), (ErrorClass.Offline, 53), (ErrorClass.Hardware, 1117), (ErrorClass.Cloud, 362),
            (ErrorClass.Unsupported, 50), (ErrorClass.Exists, 80), (ErrorClass.Encryption, 6000), (ErrorClass.CrossDevice, 17),
        ];
        Assert.Equal(Enum.GetValues<ErrorClass>().Where(kind => kind != ErrorClass.Io), codes.Select(one => one.Kind));
        string[][] said = [.. codes.Select(one => new[] { one.Kind.ToString(), (string)ErrorText.Describe(new IOException("The system's message.", Windows(one.Code))) })];
        var baseline = new BaselineFile("FileCat.Core.Tests", "error-advice.tsv");
        if (BaselineFile.IsWritten)
        {
            baseline.Write(said);
            return;
        }

        Assert.Equal(baseline.Read(), said.OrderBy(cells => cells[0], StringComparer.Ordinal));
    }
}
