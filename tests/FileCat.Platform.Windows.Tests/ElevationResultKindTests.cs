using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Platform.Windows.Elevation;
using Xunit;

namespace FileCat.Platform.Windows.Tests;

/// <summary>
/// The administrator helper's report: who decided against the plan is a value, and every text goes over in English for the
/// journal and in a form that the other side can show in its own language.
/// </summary>
public sealed class ElevationResultKindTests
{
    private const string Nonce = "0123456789ABCDEF0123456789ABCDEF";

    static ElevationResultKindTests() => Loc.AddCatalogsForTest(CoreCatalog.Table);

    [Fact]
    public void Declined_is_a_kind()
    {
        var declined = Send(ElevationResult.DeclinedFor(Nonce));
        Assert.Equal((RefusalKind.Declined, false, null), (declined.Kind, declined.Consented, declined.Refused));
        Assert.Null(declined.Refusal);

        // A reason decides nothing by its words.
        var refused = Send(ElevationResult.RefusedWith(Nonce, LocalizedText.Rendered("declined")));
        Assert.Equal((RefusalKind.Refused, "declined"), (refused.Kind, refused.Refused));
        Assert.Equal("declined", refused.Refusal!);
    }

    [Fact]
    public void Refusal_text_arrives_with_its_rendering()
    {
        ElevationResult sent;
        string shown;
        using (Loc.UseForTest("qps-ploc"))
        {
            shown = JobsMsg.LinkNoLongerExistsText;
            sent = ElevationResult.RefusedWith(Nonce, JobsMsg.LinkNoLongerExistsText);
        }
        Assert.StartsWith("[", shown);
        Assert.DoesNotContain("[", sent.Refused);

        // A message that only the helper has.
        var foreign = Send(sent with { RefusedText = sent.RefusedText!.Replace("Core.Jobs.LinkNoLongerExists", "PrivilegedHost.Refusals.OfItsOwn") });
        using (Loc.UseForTest("qps-ploc")) Assert.Equal(shown, foreign.Refusal!);
        using (Loc.UseForTest("en")) Assert.Equal(sent.Refused, foreign.Refusal!);
        Assert.Equal(sent.Refused, foreign.Refusal!.ToEnglish());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("qps-ploc")]
    [InlineData("qps-plocm")]
    public void Requester_renders_its_own_language_when_it_has_the_message(string language)
    {
        ElevationResult result;
        using (Loc.UseForTest("qps-ploc"))
            result = Send(new ElevationResult
            {
                Nonce = Nonce, Consented = true, Finished = true,
                Steps = [ElevatedStepResult.Of(0, ElevatedOutcome.Failed, JobsMsg.LinkNoLongerExistsText, 0, 1)],
            });
        using var scope = Loc.UseForTest(language);
        var step = Assert.Single(result.Steps);
        Assert.Equal(JobsMsg.LinkNoLongerExistsText.ToString(), step.Text);
        Assert.Equal(JobsMsg.LinkNoLongerExistsText.ToEnglish(), step.Message);
        Assert.Equal((0, 1), (step.ItemsDone, step.ItemsFailed));
    }

    [Fact]
    public void Committed_step_carries_no_second_text()
    {
        var step = ElevatedStepResult.Of(3, ElevatedOutcome.Committed, JobsMsg.LinkNoLongerExistsText, 1);
        Assert.Null(step.MessageText);
        Assert.Equal(JobsMsg.LinkNoLongerExistsText.ToEnglish(), step.Text);
    }

    /// <summary>A report that the reader would refuse for its size loses the second texts, never a step or its English.</summary>
    [Fact]
    public void Report_above_the_limit_keeps_every_step_in_English()
    {
        var message = LocalizedText.Of(MessageArg.Path(PathValue.Local(@"C:\" + new string('n', 3_000)), ushort.MaxValue));
        var sent = new ElevationResult
        {
            Nonce = Nonce, Consented = true, Finished = true,
            Steps = [.. Enumerable.Range(0, 5_000).Select(index => ElevatedStepResult.Of(index, ElevatedOutcome.Failed, message, 0, 1))],
        };
        Assert.All(sent.Steps, step => Assert.NotNull(step.MessageText));

        var bytes = ElevationPlanCodec.SerializeResult(sent);
        Assert.InRange(bytes.Length, 1, ElevationPlanCodec.MaxPlanBytes);
        var read = ElevationPlanCodec.ParseResult(bytes);
        Assert.Equal(sent.Steps.Select(step => (step.Index, step.Message)), read.Steps.Select(step => (step.Index, step.Message)));
        Assert.All(read.Steps, step => Assert.Null(step.MessageText));
    }

    /// <summary>The report as the other process reads it from the exchange's file.</summary>
    private static ElevationResult Send(ElevationResult result) => ElevationPlanCodec.ParseResult(ElevationPlanCodec.SerializeResult(result));
}
