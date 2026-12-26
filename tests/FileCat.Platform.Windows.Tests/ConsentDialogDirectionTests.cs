using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.PrivilegedHost;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The administrator helper's windows in a language that reads from right to left: the flags that Windows gets, and values
/// whose characters keep their order. English gets neither.
/// </summary>
public sealed class ConsentDialogDirectionTests
{
    private const char LeftToRight = (char)0x2066, EndOfIsolate = (char)0x2069;

    [Theory]
    [InlineData("en", 0u)]
    [InlineData("qps-ploc", 0u)]
    [InlineData("qps-plocm", 0x2000u)]
    public void Task_dialog_gets_the_right_to_left_flag_for_a_right_to_left_language_only(string language, uint layout)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        using var scope = Loc.UseForTest(language);
        var windows = new RecordedConsentWindows { Pressed = ConsentDialog.RunButton };
        Assert.True(ConsentDialog.Ask("headline", "content", ["1. step"], "footer", windows));
        Assert.True(ConsentDialog.Ask("headline", "content", ["1. step", "21. step"], "footer", windows));
        Assert.True(ConsentDialog.AskFileSecurity(ElevatedVerb.InspectFileSecurity, "content", ["1. step"], "footer", () => true, windows));
        Assert.True(ConsentDialog.AskFileSecurity(ElevatedVerb.ChangeFileSecurity, "content", ["1. step"], "footer", () => true, windows));
        Assert.True(ConsentDialog.AskMetadata("headline", "content", ["1. step"], "footer", () => true, () => false, windows));
        ConsentDialog.Refuse(LocalizedText.Rendered("reason"), windows);

        // TDF_ALLOW_DIALOG_CANCELLATION, TDF_EXPANDED_BY_DEFAULT, TDF_CALLBACK_TIMER and TDF_SIZE_TO_CONTENT are as they were.
        Assert.Equal(new uint[] { 0x0100_0088, 0x0100_0088, 0x0100_0888, 0x0100_0888, 0x0100_0888, 0x0100_0008 }.Select(flags => flags | layout),
            windows.Dialogs.Select(shown => shown.Flags));
        Assert.Empty(windows.Boxes);
    }

    [Theory]
    [InlineData("en", 0u)]
    [InlineData("qps-ploc", 0u)]
    [InlineData("qps-plocm", 0x0018_0000u)]
    public void Fallback_message_box_gets_both_right_to_left_flags(string language, uint reading)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        using var scope = Loc.UseForTest(language);
        var windows = new RecordedConsentWindows { Pressed = null, Answer = 6 /* IDYES */ };
        Assert.True(ConsentDialog.Ask("headline", "content", ["1. step"], "footer", windows));
        Assert.False(ConsentDialog.Ask("headline", "content", ["1. step", "21. step"], "footer", windows)); // it could not show them all
        ConsentDialog.Refuse(LocalizedText.Rendered("reason"), windows);

        // MB_YESNO, MB_ICONWARNING, MB_DEFBUTTON2 and MB_TOPMOST; the two others only say why nothing ran: MB_ICONERROR.
        Assert.Equal(new uint[] { 0x4_0134, 0x10, 0x10 }.Select(flags => flags | reading), windows.Boxes.Select(shown => shown.Type));
        if (language != "en") return;
        Assert.Equal(
        [
            "headline\n\ncontent\n\n1. step\n\nfooter\n\nRun these steps as administrator?",
            "Nothing was run.\n\nheadline\n\ncontent\n\nThis window cannot show all of its steps, so it does not ask for approval.",
            "Nothing was run.\n\nreason",
        ], windows.Boxes.Select(shown => shown.Text));
        Assert.Equal(["FileCat — administrator operation", "FileCat — administrator operation", "FileCat"], windows.Boxes.Select(shown => shown.Caption));
    }

    /// <summary>
    /// The marks around a value are FileCat's own. Those in a name are written out as before, so that a plan can neither open
    /// an isolate nor close one.
    /// </summary>
    [Theory]
    [InlineData("en", false)]
    [InlineData("qps-plocm", true)]
    public void Paths_in_the_consent_text_are_isolated_left_to_right(string language, bool mirrored)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        const string Volume = @"\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}\";
        string plain = Volume + @"folder (1)\notes.txt", hebrewName = "" + (char)0x05D0 + (char)0x05D1, hebrew = Volume + hebrewName + @"\notes.txt";
        string hostile = Volume + "a" + EndOfIsolate + (char)0x202E + "b";
        var plan = new ElevationPlan
        {
            Nonce = ElevationPlanCodec.NewNonce(), CreatedUtc = DateTime.UtcNow, UserSid = WindowsIdentity.GetCurrent().User!.Value,
            RequesterProcessId = Environment.ProcessId, Title = "Delete " + EndOfIsolate + "three items",
            Steps = [.. new[] { plain, hebrew, hostile }.Select(path => new ElevatedStep(ElevatedVerb.DeleteTree) { Path = path })],
        };
        Assert.Empty(ElevationPlanCodec.Validate(plan, DateTime.UtcNow));

        using var scope = Loc.UseForTest(language, isolation: true);
        var windows = new RecordedConsentWindows { Pressed = ConsentDialog.RunButton };
        Assert.True(ConsentDialog.Ask(ConsentDialog.Headline(plan), ElevationConsent.Coverage(plan), ElevationConsent.Pages(plan), "footer", windows));

        var shown = Assert.Single(windows.Dialogs);
        Assert.Equal(mirrored, (shown.Flags & ConsentDialog.RightToLeftLayout) != 0);
        Assert.Equal("Delete \\u2069three items", shown.Instruction);
        string[] steps = Assert.Single(shown.Pages).Split('\n');
        Assert.Equal(3, steps.Length);
        Assert.Equal(mirrored, steps[0].Contains(LeftToRight + plain + EndOfIsolate, StringComparison.Ordinal));
        Assert.Contains(plain, steps[0], StringComparison.Ordinal);
        // The whole path, and in it each component with right-to-left letters.
        Assert.Contains(LeftToRight + Volume + LeftToRight + hebrewName + EndOfIsolate + @"\notes.txt" + EndOfIsolate, steps[1], StringComparison.Ordinal);
        Assert.Contains(Volume + @"a\u2069\u202Eb", steps[2], StringComparison.Ordinal);
        Assert.All(steps, step => Assert.Equal(step.Count(c => c is >= LeftToRight and < EndOfIsolate), step.Count(c => c == EndOfIsolate)));
        Assert.DoesNotContain((char)0x202E, shown.Pages[0]);
    }
}

/// <summary>Stands in for the two windows of Windows, and keeps what it was asked to show.</summary>
internal sealed class RecordedConsentWindows : IConsentWindows
{
    /// <summary>The button that closes the task dialog; null for a Windows that cannot show one.</summary>
    public int? Pressed { get; set; }
    public int Answer { get; init; }
    public List<ConsentWindow> Dialogs { get; } = [];
    public List<(string Text, string Caption, uint Type)> Boxes { get; } = [];

    public int? TaskDialog(ConsentWindow window, Func<bool>? isCurrent)
    {
        if (Pressed is not null) Dialogs.Add(window);
        return Pressed;
    }

    public int MessageBox(string text, string caption, uint type)
    {
        Boxes.Add((text, caption, type));
        return Answer;
    }
}
