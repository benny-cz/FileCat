using System.Security.Principal;
using System.Text;
using FileCat.Core.Analysis;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Platform.Windows.Analysis;
using FileCat.Platform.Windows.Elevation;
using FileCat.PrivilegedHost;
using FileCat.PrivilegedHost.Messages;
using BrokerProgram = FileCat.PrivilegedHost.Program;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The administrator helper knows what a plan asks for by the verb of its step
/// (<c>docs/design/localization/CONVERSION_RULES.md</c> §5, T-41). The titles of the three fixed kinds are tokens of the
/// plan's format: the same bytes in every language, compared and never shown.
/// </summary>
public sealed class ConsentRequestKindTests
{
    private const string Volume = @"\\?\Volume{01234567-89ab-cdef-0123-456789abcdef}\";
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    public static TheoryData<ElevatedVerb, string> FixedKinds => new()
    {
        { ElevatedVerb.InspectFileSecurity, "Inspect FileCat security metadata" },
        { ElevatedVerb.ChangeFileSecurity, "Apply a reviewed FileCat security change" },
        { ElevatedVerb.EnumerateNtfsMetadata, "Read whole-volume NTFS metadata" },
    };

    /// <summary>A file security plan never reaches the helper's general consent, and no other plan leaves it, whatever their titles say.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void File_security_request_is_recognized_by_its_verb_under_a_pseudo_language(string language)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        using var scope = Loc.UseForTest(language);
        foreach (var verb in new[] { ElevatedVerb.InspectFileSecurity, ElevatedVerb.ChangeFileSecurity })
        {
            var plan = Plan(verb);
            Assert.True(ElevationPlanCodec.IsFileSecurityPlan(plan));
            Assert.True(ElevationPlanCodec.IsFileSecurityPlan(plan with { Title = "Create a folder" }));
            Assert.Equal((2, null, null), Serve(plan));

            // An ordinary plan that only bears the title is asked about as what it is.
            var folder = Folder(plan.Title);
            Assert.False(ElevationPlanCodec.IsFileSecurityPlan(folder));
            var (code, headline, page) = Serve(folder);
            Assert.Equal((ElevationBroker.ConsentDeclinedExitCode, plan.Title), (code, headline));
            Assert.Contains("made", page, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(FixedKinds))]
    public void Helper_headline_follows_the_verb_not_the_title(ElevatedVerb verb, string title)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        var plan = Plan(verb);
        var altered = plan with { Title = title + " and more" };
        using (Loc.UseForTest("en"))
        {
            Assert.Equal(title, ConsentDialog.Headline(plan));
            Assert.Equal(title, ConsentDialog.Headline(altered));
        }
        using (Loc.UseForTest("qps-ploc"))
        {
            string headline = ConsentDialog.Headline(plan);
            Assert.StartsWith("[", headline, StringComparison.Ordinal);
            Assert.DoesNotContain(title, headline, StringComparison.Ordinal);
            Assert.Equal(headline, ConsentDialog.Headline(altered));

            // The title is still a part of the format: a plan with another one is refused.
            Assert.Empty(ElevationPlanCodec.Validate(plan, Now));
            Assert.Equal(verb == ElevatedVerb.EnumerateNtfsMetadata ? "The NTFS metadata plan has invalid requester fields."
                : "The file security request has invalid requester fields.", Assert.Single(ElevationPlanCodec.Validate(altered, Now)).ToEnglish());
        }
    }

    /// <summary>Each of the two has its own window, headline and button, and only that button approves.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    public void File_security_change_and_inspection_take_their_own_branches(string language)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        using var scope = Loc.UseForTest(language);
        var windows = new RecordedConsentWindows { Pressed = ConsentDialog.RunButton };
        Assert.True(Ask(ElevatedVerb.InspectFileSecurity));
        Assert.True(Ask(ElevatedVerb.ChangeFileSecurity));
        Assert.Equal(
        [
            (ConsentMsg.SecurityInspectionWindow, ConsentMsg.FileSecurityInspectHeadline, ConsentMsg.InspectSecurity),
            (ConsentMsg.SecurityChangeWindow, ConsentMsg.FileSecurityChangeHeadline, ConsentMsg.ApplySecurityChange),
        ], windows.Dialogs.Select(shown => (shown.Title, shown.Instruction, Assert.Single(shown.Buttons).Text)));
        Assert.All(windows.Dialogs, shown => Assert.Equal(("content", "footer", "1. step"), (shown.Content, shown.Footer, Assert.Single(shown.Pages))));

        // An answer that came too late, another button and a Windows that cannot show the window approve nothing.
        Assert.False(Ask(ElevatedVerb.ChangeFileSecurity, isCurrent: false));
        windows.Pressed = windows.Dialogs[0].DefaultButton;
        Assert.False(Ask(ElevatedVerb.ChangeFileSecurity));
        windows.Pressed = null;
        Assert.False(Ask(ElevatedVerb.ChangeFileSecurity));
        Assert.Empty(windows.Boxes);

        bool Ask(ElevatedVerb verb, bool isCurrent = true) =>
            ConsentDialog.AskFileSecurity(verb, "content", ["1. step"], "footer", () => isCurrent, windows);
    }

    [Theory]
    [MemberData(nameof(FixedKinds))]
    public void Titles_stay_the_byte_exact_tokens(ElevatedVerb verb, string title)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The administrator helper is Windows'.");
        byte[] english, pseudo;
        using (Loc.UseForTest("en")) english = ElevationPlanCodec.Serialize(Plan(verb));
        using (Loc.UseForTest("qps-ploc"))
        {
            // The title for people beside it never enters the plan's file.
            pseudo = ElevationPlanCodec.Serialize(Plan(verb) with { TitleText = ConsentMsg.PlanEmptyText });
            Assert.Empty(ElevationPlanCodec.Validate(ElevationPlanCodec.Parse(pseudo), Now));
        }
        Assert.Equal(english, pseudo);
        Assert.Contains($"\"Title\":\"{title}\"", Encoding.UTF8.GetString(pseudo), StringComparison.Ordinal);
    }

    /// <summary>The helper's whole way with a plan, and what its general consent was given; every other way out of it would be a second result.</summary>
    private static (int Code, string? Headline, string? Page) Serve(ElevationPlan plan)
    {
        string root = Path.Combine(Path.GetTempPath(), "filecat-consent-kind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string? headline = null, page = null;
            using var request = ElevationExchange.Create(Path.Combine(root, "exchange"), plan);
            using var exchange = BrokerExchange.Open(request.VolumePlanPath);
            var services = new BrokerProgram.RunServices(() => Now, (_, _) => null, (_, _) => true,
                (title, _, pages, _) =>
                {
                    Assert.Null(headline);
                    (headline, page) = (title, Assert.Single(pages));
                    return false;
                },
                refusal => Assert.Fail(refusal), (_, _, _, _) => throw new InvalidOperationException("The raw device route ran."),
                (_, _) => throw new InvalidOperationException("The metadata route ran."),
                AskFileSecurity: (_, _, _, _, _) => throw new InvalidOperationException("This process is not an installed FileCat, yet it was believed."));
            return (BrokerProgram.Run(exchange, request.Hash, root, services), headline, page);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static ElevationPlan Folder(string title) => new()
    {
        Nonce = Id(7), CreatedUtc = Now, UserSid = WindowsIdentity.GetCurrent().User!.Value, UserName = "tester", RequesterProcessId = Environment.ProcessId,
        Title = title, Steps = [new(ElevatedVerb.CreateDirectory) { Destination = Volume + "folder", Name = "made" }],
    };

    private static ElevationPlan Plan(ElevatedVerb verb) => new()
    {
        Version = verb == ElevatedVerb.EnumerateNtfsMetadata ? ElevationPlan.CurrentVersion : ElevationPlan.FileSecurityVersion,
        Nonce = Id(7, 64), CreatedUtc = Now, UserSid = "S-1-5-21-1-2-3-1000", RequesterProcessId = 123,
        Title = verb switch
        {
            ElevatedVerb.InspectFileSecurity => ElevationPlanCodec.FileSecurityInspectTitle,
            ElevatedVerb.ChangeFileSecurity => ElevationPlanCodec.FileSecurityChangeTitle,
            _ => ElevationPlanCodec.MetadataTitle,
        },
        Steps = [verb == ElevatedVerb.EnumerateNtfsMetadata
            ? new(verb) { NtfsMetadata = new(Volume, Id(5, 16), Id(1), 1, 2, "S-1-5-5-3-4", Id(6, 48), NtfsMetadataProtocol.Version,
                AnalysisLimits.Observations, ElevationPlanCodec.MetadataFields) }
            : new(verb) { Path = Volume + "test.txt", FileSecurity = Scope(verb == ElevatedVerb.ChangeFileSecurity) }],
    };

    private static ElevatedFileSecurityScope Scope(bool change) =>
        new(Id(5, 16), [Id(1), Id(2)], PermissionObjectKind.File, 1, 12345, 1, "S-1-5-5-10-20", Id(6, 48), PermissionSections.Owner, PermissionScope.Objects,
            change ? new(ElevatedFileSecurityOperation.AssignOwner, Id(3, 64), Id(4, 64), OwnerSid: "S-1-5-32-544") : null);

    private static string Id(int id, int width = 32) => id.ToString($"X{width}", System.Globalization.CultureInfo.InvariantCulture);
}
