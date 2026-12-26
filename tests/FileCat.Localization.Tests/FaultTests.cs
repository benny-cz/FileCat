using System.Collections;
using FileCat.Core.Diagnostics;
using FileCat.Core.Localization;
using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// Exceptions with a text of FileCat's: the interface shows them in its language, and a log has them in English
/// (<c>docs/design/FILECAT_LOCALIZATION_IMPLEMENTATION_PLAN.md</c> §4.3).
/// </summary>
public sealed class FaultTests
{
    private static readonly SampleMessages Sample = new("""
        "InUse": { "text": "The file “{name}” is in use", "args": { "name": "name" }, "deferred": true, "role": "error" },
        "Stopped": { "text": "The copy job has stopped", "deferred": true, "role": "error" }
        """, ("qps-ploc", "InUse", "[{name}!]"), ("qps-ploc", "Stopped", "[!]"));

    [Fact]
    public void New_creates_the_type_with_the_rendered_message()
    {
        using var scope = Pseudo();

        var fault = Fault.New<InvalidOperationException>(InUse("a.txt"));

        Assert.IsType<InvalidOperationException>(fault);
        Assert.Equal("[a.txt!]", fault.Message);
        Assert.Equal("The file “a.txt” is in use", Fault.English(fault));
        Assert.Null(fault.InnerException);
    }

    [Fact]
    public void New_with_inner()
    {
        using var scope = Pseudo();
        var inner = new IOException("outside");

        var fault = Fault.New<IOException>(InUse("a.txt"), inner);

        Assert.Equal("[a.txt!]", fault.Message);
        Assert.Same(inner, fault.InnerException);
        Assert.Equal(InUse("a.txt"), LocalizedText.Of(fault));
        Assert.Null(Fault.New<IOException>(InUse("a.txt"), inner: null).InnerException);
    }

    [Fact]
    public void Attach_keeps_the_exception()
    {
        var exception = new CodeException(5);

        Assert.Same(exception, Fault.Attach(exception, InUse("a.txt")));
        Assert.Equal("The file “a.txt” is in use", Fault.English(exception));
        Fault.Attach(exception, InUse("b.txt"));
        Assert.Equal(InUse("b.txt"), LocalizedText.Of(exception));

        // The runtime keeps one exception for some cases, and its data cannot be changed.
        var shared = new ReadOnlyDataException();
        Assert.Same(shared, Fault.Attach(shared, InUse("a.txt")));
        Assert.Equal(shared.Message, Fault.English(shared));
    }

    [Fact]
    public void Of_returns_the_attached_text()
    {
        var text = InUse("a.txt");

        Assert.Same(text, LocalizedText.Of(Fault.New<IOException>(text)));
        Assert.Same(text, Fault.New<IOException>(text).Data[Fault.DataKey]);
        Assert.Null(LocalizedText.Of(new IOException("outside")));
    }

    /// <summary>The reason why something failed, for code that acts on it: the message is for people.</summary>
    [Fact]
    public void Reason_is_found_in_the_exception_and_in_those_it_wraps()
    {
        var error = Fault.New<IOException>(InUse("a.txt"));
        Assert.Equal(Reason.None, Fault.Reason<Reason>(error));

        Fault.SetReason(error, Reason.InUse);
        Assert.Equal(Reason.InUse, Fault.Reason<Reason>(error));
        Assert.Equal(Other.None, Fault.Reason<Other>(error)); // each kind of reason stands for itself
        Fault.SetReason(error, Other.Local);
        Assert.Equal((Reason.InUse, Other.Local), (Fault.Reason<Reason>(error), Fault.Reason<Other>(error)));

        // An exception's own reason comes before the one it wraps, also where it wraps several.
        var wrapped = new InvalidOperationException("outer", error);
        Assert.Equal(Reason.InUse, Fault.Reason<Reason>(new AggregateException(new IOException("outside"), wrapped)));
        Fault.SetReason(wrapped, Reason.Removed);
        Assert.Equal((Reason.Removed, Other.Local), (Fault.Reason<Reason>(wrapped), Fault.Reason<Other>(wrapped)));

        // The runtime keeps one exception for some cases, and its data cannot be changed.
        var shared = new ReadOnlyDataException();
        Fault.SetReason(shared, Reason.InUse);
        Assert.Equal(Reason.None, Fault.Reason<Reason>(shared));
    }

    private enum Reason { None, InUse, Removed }

    private enum Other { None, Local }

    [Fact]
    public void English_of_a_foreign_exception_is_its_message()
    {
        Assert.Equal("outside", Fault.English(new IOException("outside")));

        // An exception that holds several repeats their messages in its own.
        using var scope = Pseudo();
        var several = new AggregateException("Two problems.", Fault.New<IOException>(InUse("a.txt")), new IOException("outside"));
        Assert.Equal("Two problems. ([a.txt!]) (outside)", several.Message);
        Assert.Equal("Two problems. (The file “a.txt” is in use) (outside)", Fault.English(several));
    }

    [Fact]
    public void EnglishDetails_has_the_layout_of_ToString_with_English_messages()
    {
        // Without a text of FileCat's it is what .NET writes.
        var plain = Thrown(new InvalidOperationException("outer", Thrown(new IOException("inner", Thrown(new CodeException(7))))));
        Assert.Equal(plain.ToString(), Fault.EnglishDetails(plain));
        Assert.Equal(new IOException("").ToString().TrimEnd(' ', ':'), Fault.EnglishDetails(new IOException("")));

        using var scope = Pseudo();
        var fault = Thrown(Fault.New<InvalidOperationException>(Sample.Text("Stopped"), Thrown(Fault.New<IOException>(InUse("a.txt")))));
        string details = Fault.EnglishDetails(fault);
        Assert.Equal(fault.ToString().Replace("[!]", "The copy job has stopped", StringComparison.Ordinal).Replace("[a.txt!]", "The file “a.txt” is in use", StringComparison.Ordinal), details);
        string[] lines = details.Split(Environment.NewLine);
        Assert.Equal(("System.InvalidOperationException: The copy job has stopped", " ---> System.IO.IOException: The file “a.txt” is in use", "   --- End of inner exception stack trace ---"), (lines[0], lines[1], lines[3]));
        Assert.StartsWith("   at ", lines[2], StringComparison.Ordinal);
        Assert.StartsWith("   at ", lines[4], StringComparison.Ordinal);
        Assert.Equal(5, lines.Length);

        var several = new AggregateException("Two problems.", Fault.New<IOException>(InUse("a.txt")), new IOException("outside"));
        Assert.Equal(string.Join(Environment.NewLine,
            "System.AggregateException: Two problems. (The file “a.txt” is in use) (outside)",
            " ---> (Inner Exception #0) System.IO.IOException: The file “a.txt” is in use",
            "   --- End of inner exception stack trace ---",
            " ---> (Inner Exception #1) System.IO.IOException: outside",
            "   --- End of inner exception stack trace ---"), Fault.EnglishDetails(several));
    }

    [Fact]
    public void New_for_a_type_without_a_message_constructor_throws_MissingMethodException()
    {
        for (int i = 0; i < 2; i++)
        {
            Assert.Throws<MissingMethodException>(() => Fault.New<CodeException>(Sample.Text("Stopped")));
            var missing = Assert.Throws<MissingMethodException>(() => Fault.New<CodeException>(Sample.Text("Stopped"), new IOException()));
            Assert.Contains(nameof(CodeException), missing.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Log_record_is_English_under_a_pseudo_language()
    {
        using var scope = Pseudo();
        var time = new DateTime(2026, 12, 21, 14, 5, 9, DateTimeKind.Utc);

        string record = AppLog.Record(time, LogLevel.Error, "Copying failed", Fault.New<IOException>(InUse("a.txt"), new IOException("outside")), diagnosticMode: true);

        Assert.Equal("2026-12-21T14:05:09.0000000Z Error   Copying failed | IOException: The file “a.txt” is in use", record);
    }

    private static IDisposable Pseudo() => Loc.UseForTest(Sample.Language("qps-ploc"), isolation: true);

    private static LocalizedText InUse(string name) => Sample.Text("InUse", MessageArg.Name(name));

    private static T Thrown<T>(T exception) where T : Exception
    {
        try { throw exception; }
        catch (T thrown) { return thrown; }
    }

    private sealed class CodeException(int code) : Exception($"Code {code}");

    private sealed class ReadOnlyDataException() : Exception("shared")
    {
        public override IDictionary Data { get; } = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
    }
}
