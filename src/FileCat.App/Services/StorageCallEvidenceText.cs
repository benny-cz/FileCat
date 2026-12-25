using System.Globalization;
using System.Text;
using FileCat.App.Messages;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

internal static class StorageCallEvidenceText
{
    internal static string Format(StorageCallEvidencePage page, bool activeAtCapture)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.AppendLine(value);
        void Observation(LocalizedText label, LocalizedText eligibility, StorageObservation observation)
        {
            Line(Fmt.LabelValue(label, Fmt.Clauses(ReportTextMsg.CompressionFactText(observation.Compression), ReportTextMsg.EfsFactText(observation.Efs),
                observation.IsDirectory ? ReportTextMsg.KindDirectoryText : ReportTextMsg.KindFileText, Identity(observation.Identity))));
            if (observation.Ineligible is { } problem) Problem(eligibility, problem);
        }
        void Problem(LocalizedText label, StorageProblem problem) =>
            Line(Fmt.LabelValue(label, Fmt.Clauses(problem.Kind.DisplayName(),
                problem.IsError ? ReportTextMsg.ProblemIsErrorText : ReportTextMsg.ProblemIsWarningText,
                ReportValues.Code(ReportQuotes.Code(problem.Code)), ReportValues.Code(ReportQuotes.Code(problem.Message)))));
        bool efs = page.Action is StorageAction.EncryptEfs or StorageAction.DecryptEfs;
        Line(ReportTextMsg.FileCatRecordedStorageCalls);
        if (Fmt.LanguageLine() is { } language) Line(language);
        Line(ReportTextMsg.HistoricalEvidenceOnly);
        Line(ReportTextMsg.QuotedStringsUseJsonEscaping);
        Line(Fmt.LabelValue(ReportTextMsg.ActionText, StorageOperationText.Action(page.Action)));
        Line(Fmt.LabelValue(ReportTextMsg.ScopeText, StorageOperationText.Scope(page.Scope)));
        Line(ReportTextMsg.ReviewRevision(page.ReviewRevision.ToString("D")));
        EfsConsent(page.EfsConsent, Line);
        Line(ReportTextMsg.JournalId(page.Prefix.JobId.ToString("D")));
        Line(Fmt.LabelValue(ReportTextMsg.RecordedThroughSequenceText, ReportValues.Plain(page.Prefix.Sequence)));
        Line(Fmt.LabelValue(ReportTextMsg.DurableByteEndpointText, ReportValues.Plain(page.Prefix.ByteLength)));
        Line(ReportTextMsg.DurableSnapshotSha256(page.Prefix.Sha256));
        Line(ReportTextMsg.PagesStayAtThisExactPrefix);
        Line(ReportTextMsg.CallDetails);
        foreach (var call in page.Calls)
        {
            Line(); Line(ReportTextMsg.CallHeading(call.Call, call.SourceIndex + 1)); Line(ReportTextMsg.PathLine(PathValue.Local(call.Path)));
            Line(Fmt.LabelValue(ReportTextMsg.HeldIdentityText, Identity(call.Identity)));
            Observation(ReportTextMsg.BeforeText, ReportTextMsg.BeforeEligibilityText, call.Before);
            Line(Fmt.LabelValue(efs ? ReportTextMsg.DesiredEfsStateText : ReportTextMsg.DesiredCompressionStateText, call.Desired.DisplayName()));
            if (call.EfsConsentId is { } consentId) Line(ReportTextMsg.EfsScopeConsent(consentId.ToString("D")));
            if (call.EfsReviewedKey is { } key)
            {
                Line(ReportTextMsg.ReviewedEfsCertificate(ReportQuotes.Code(key.CertificateSha1)));
                Line(ReportTextMsg.InvokingAccountSid(ReportQuotes.Code(key.InvokerSid)));
                Line(key.Choice == StorageEfsRecoveryChoice.WindowsReportedExport
                    ? ReportTextMsg.WindowsReportedPrivateKeyExport
                    : ReportTextMsg.RecoveryArrangementAcknowledged);
            }
            if (call.Disposition is not { } disposition)
                Line(activeAtCapture ? ReportTextMsg.PendingAtThisActiveSnapshot : ReportTextMsg.NoResultRecordedAtThisPrefix);
            else
            {
                Line(ReportTextMsg.CallDispositionLine(disposition));
                if (call.NoCallReason is { } reason) Line(ReportTextMsg.NoCallReasonLine(reason));
                if (call.Result is { } result)
                {
                    Line(Fmt.Clauses(Fmt.LabelValue(ReportTextMsg.NativeCallAttemptedText, Truth(result.NativeCallAttempted)),
                        Fmt.LabelValue(ReportTextMsg.ObservedEffectText, result.Effect.DisplayName())));
                    Observation(ReportTextMsg.ResultBeforeText, ReportTextMsg.ResultBeforeEligibilityText, result.Before);
                    if (result.After is { } after) Observation(ReportTextMsg.ResultAfterText, ReportTextMsg.ResultAfterEligibilityText, after);
                    else Line(Fmt.LabelValue(ReportTextMsg.ResultAfterText, ReportTextMsg.UnavailableText));
                    if (result.EfsKeys is { } keys)
                    {
                        Line(keys.UserAssociationsEstablished ? ReportTextMsg.WindowsReportedEfsUserAssociations : ReportTextMsg.SomeEfsUserAssociationsNotEstablished);
                        foreach (var observed in keys.Keys) Line(ReportTextMsg.ObservedEfsCertificate(ReportQuotes.Code(observed.CertificateSha1), observed.State.DisplayName()));
                    }
                    else if (call.EfsReviewedKey is not null && result.NativeCallAttempted)
                        Line(ReportTextMsg.ResultingEfsKeyAssociationsUnavailable);
                    if (result.Problem is { } problem) Problem(ReportTextMsg.ResultReasonText, problem);
                }
                else Line(ReportTextMsg.NoMutationResultAccompaniesRecord);
            }
        }
        Line();
        Line(page.Calls.Length == 0 ? ReportTextMsg.NoFurtherCallsInPrefix
            : Fmt.Sentences(ReportTextMsg.DisplayedCallsText(page.Calls[0].Call, page.Calls[^1].Call),
                page.More ? ReportTextMsg.MoreExactRecordsRemainText : ReportTextMsg.EndOfCapturedCallRecordsText));
        return text.ToString();
    }

    internal static void EfsConsent(StorageEfsConsent? consent, Action<string> line)
    {
        if (consent is null) return;
        line(ReportTextMsg.RecordedEfsScopeConsent(consent.ConsentId.ToString("D")));
        line(Fmt.LabelValue(ReportTextMsg.ConcurrentLinkChangeLimitationAcceptedText, Truth(consent.Acknowledgments.AcceptConcurrentLinkChange)));
        line(consent.Action == StorageAction.EncryptEfs
            ? Fmt.LabelValue(ReportTextMsg.RemovalOfCompressionAcceptedText, Truth(consent.Acknowledgments.AcceptAllStreamDecompression))
            : ReportTextMsg.AllStreamDecompressionNotApplicable);
        line(ReportTextMsg.TheseAcknowledgmentsDoNotEstablish);
    }

    /// <summary>The numbers of a file as a call recorded them. A volume without a verified binding shows the null of JSON.</summary>
    private static LocalizedText Identity(StorageObjectIdentity identity) =>
        ReportTextMsg.StorageIdentityFactsText(identity.Volume.ToString("X16", CultureInfo.InvariantCulture), ReportQuotes.Code(identity.VolumeBinding), ReportQuotes.Code(identity.ObjectId));

    private static LocalizedText Truth(bool value) => value ? ReportTextMsg.FactIsTrueText : ReportTextMsg.FactIsFalseText;
}
