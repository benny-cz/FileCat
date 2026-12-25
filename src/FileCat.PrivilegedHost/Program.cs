using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.PrivilegedHost.Messages;

namespace FileCat.PrivilegedHost;

/// <summary>
/// FileCat's per-plan administrator broker (ADR-14, plan §6.2). Started by UAC for one plan: it checks where it runs,
/// reads and verifies the plan, shows it, runs exactly it after the user approves, reports every step, and exits.
/// There is no other entry point: no commands, scripts, or libraries are accepted from the requester.
/// Exit codes: 0 the plan ran (see its report), 1 declined, 2 refused, 3 not elevated.
/// </summary>
internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Never load code from the working directory or from a folder the requester chose.
        SetDllDirectory("");
        Directory.SetCurrentDirectory(Environment.SystemDirectory);
        if (!TryParse(StartLanguage(args, out _), out var planPath, out var hash))
        {
            ConsentDialog.Refuse(ConsentMsg.StartedWithoutPlanText);
            return 2;
        }
        using (var identity = WindowsIdentity.GetCurrent())
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 3;
        string self = Environment.ProcessPath ?? "";
        if (!ElevationBroker.IsProtectedLocation(self))
        {
            ConsentDialog.Refuse(ConsentMsg.HelperNotInstalledText);
            return 2;
        }
        BrokerExchange exchange;
        try { exchange = BrokerExchange.Open(planPath); }
        catch (Exception ex) when (IsExpected(ex))
        {
            ConsentDialog.Refuse(ConsentMsg.PlanFolderNotOpenedText(ErrorText.ForPeople(ex)));
            return 2;
        }
        using (exchange) return Run(exchange, hash, Path.GetDirectoryName(self)!);
    }

    private static int Run(BrokerExchange exchange, string hash, string brokerDirectory) =>
        Run(exchange, hash, brokerDirectory, new RunServices(() => DateTime.UtcNow,
            ElevationBroker.CheckRequester, ElevationBroker.TryClaimNonce, ConsentDialog.Ask,
            ConsentDialog.Refuse, FileCat.Platform.Windows.Recovery.DeviceReadHost.Run,
            ElevationBroker.AdmitNtfsMetadata, ConsentDialog.AskMetadata, ConsentDialog.AskFileSecurity, RecoveryCensus.Refusal));

    // Keep the one-plan orchestration testable without displaying consent or opening a source device.
    // The installed entry point always supplies the real native implementations above.
    // ProcessCensus (I689): for a drive read, the census of other FileCat processes taken with this helper's rights; it
    // returns the refusal when the read must wait, or null when no other FileCat runs.
    internal sealed record RunServices(Func<DateTime> UtcNow,
        Func<ElevationPlan, string, LocalizedText?> CheckRequester, Func<string, DateTime, bool> ClaimNonce,
        Func<string, string, IReadOnlyList<string>, string, bool> Ask, Action<LocalizedText> Refuse,
        Func<string, string, string, int, LocalizedText> ReadDevice,
        Func<ElevationPlan, string, INtfsMetadataAdmission>? PrepareMetadata = null,
        AskMetadataConsent? AskMetadata = null,
        Func<ElevatedVerb, string, IReadOnlyList<string>, string, Func<bool>, bool>? AskFileSecurity = null,
        Func<int, string, LocalizedText?>? ProcessCensus = null);

    internal delegate bool AskMetadataConsent(string instruction, string content, IReadOnlyList<string> pages,
        string footer, Func<bool> isCurrent, Func<bool> stopRequested);

    internal static int Run(BrokerExchange exchange, string hash, string brokerDirectory, RunServices services)
    {
        ElevationPlan? plan = null;
        LocalizedText? refusal = null;
        string? digest = null;
        try
        {
            var bytes = exchange.ReadPlan();
            plan = ElevationPlanCodec.Parse(bytes);
            digest = ElevationPlanCodec.Hash(bytes);
            if (!string.Equals(digest, hash, StringComparison.OrdinalIgnoreCase))
                refusal = ConsentMsg.PlanChangedText;
        }
        catch (Exception ex) when (IsExpected(ex)) { refusal = ConsentMsg.PlanNotReadText(ErrorText.ForPeople(ex)); }
        if (refusal is null && plan is not null)
        {
            var problems = ElevationPlanCodec.Validate(plan, services.UtcNow());
            if (problems.Count > 0) refusal = Fmt.Sentences([.. problems]);
        }
        if (plan is not null && ElevationPlanCodec.IsFileSecurityPlan(plan))
        {
            if (refusal is null && services.AskFileSecurity is { } approveFileSecurity)
            {
                try
                {
                    var outcome = ElevationBroker.ServeFileSecurity(plan, digest!, brokerDirectory, services.ClaimNonce,
                        services.UtcNow, approveFileSecurity);
                    return outcome switch
                    {
                        FileSecurityOutcome.Inspected or FileSecurityOutcome.ChangeReported => 0,
                        FileSecurityOutcome.Declined => ElevationBroker.ConsentDeclinedExitCode,
                        _ => 2,
                    };
                }
                catch (Exception ex) when (IsExpected(ex) || ex is TimeoutException or OperationCanceledException) { }
            }
            return 2;
        }
        bool metadata = plan?.Steps is [{ Verb: ElevatedVerb.EnumerateNtfsMetadata }];
        using var admission = refusal is null && metadata ? PrepareMetadata(plan!) : null;
        if (refusal is null && plan is not null && !metadata) refusal = services.CheckRequester(plan, brokerDirectory);
        if (refusal is null && plan is not null && !services.ClaimNonce(plan.Nonce, services.UtcNow()))
            refusal = ConsentMsg.PlanUsedText;
        // I689: a FileCat without administrator rights cannot see other accounts' processes on Windows, so it leaves a
        // drive read's process census to this helper. Taken here with full rights, before consent: a read that must wait
        // asks the person nothing.
        if (refusal is null && plan is not null && plan.Steps is [{ Verb: ElevatedVerb.ReadDevice }] && services.ProcessCensus is { } census)
            refusal = census(plan.RequesterProcessId, brokerDirectory);
        if (refusal is not null || plan is null)
        {
            refusal ??= ConsentMsg.PlanEmptyText;
            Report(exchange, ElevationResult.RefusedWith(plan?.Nonce ?? "", refusal));
            services.Refuse(refusal);
            return 2;
        }

        var pages = ElevationConsent.Pages(plan);
        string content = Fmt.Sentences(ConsentMsg.RequestedByText(ElevationPlanCodec.DisplayName(plan.UserSid), plan.CreatedUtc.ToLocalTime()),
            ElevationConsent.Coverage(plan), pages.Count > 1 ? ConsentMsg.StepsAtATimeText(ElevationConsent.PageSize) : null).ToString();
        bool reading = plan.Steps is [{ Verb: ElevatedVerb.ReadDevice }];
        string footer = metadata ? ConsentMsg.MetadataFooter : reading ? ConsentMsg.ReadingFooter
            : Fmt.Sentences(ConsentMsg.StepsFooterText,
                plan.Steps.Any(s => s.Verb == ElevatedVerb.DeleteTree) ? ConsentMsg.DeletedForGoodText : null).ToString();
        string headline = ConsentDialog.Headline(plan);
        bool accepted = admission is null
            ? services.Ask(headline, content, pages, footer)
            : MetadataConsentIsCurrent() && !exchange.StopRequested() && services.AskMetadata is { } askMetadata &&
                askMetadata(headline, content, pages, footer, MetadataConsentIsCurrent, exchange.StopRequested);
        // Bind approval again before reporting consent or doing privileged work, including a Stop racing the dialog.
        if (!accepted || (admission is not null && !MetadataConsentIsCurrent()) || exchange.StopRequested())
            return Declined(plan.Nonce);
        var currentProblems = ElevationPlanCodec.Validate(plan, services.UtcNow());
        refusal = currentProblems.Count > 0 ? Fmt.Sentences([.. currentProblems])
            : metadata ? VerifyMetadata(admission!) : services.CheckRequester(plan, brokerDirectory);
        if (admission is not null && (!MetadataConsentIsCurrent() || exchange.StopRequested()))
            return Declined(plan.Nonce);
        if (refusal is not null)
        {
            Report(exchange, ElevationResult.RefusedWith(plan.Nonce, refusal));
            services.Refuse(refusal);
            return 2;
        }
        Report(exchange, new ElevationResult { Nonce = plan.Nonce, Consented = true });
        if (admission is not null)
        {
            ElevatedStepResult result;
            try { result = admission.Run(exchange.StopRequested); }
            catch (Exception error) when (IsExpected(error) || error is TimeoutException or OperationCanceledException)
            { result = ElevatedStepResult.Of(0, ElevatedOutcome.Failed, ConsentMsg.MetadataSessionUnfinishedText); }
            Report(exchange, new ElevationResult { Nonce = plan.Nonce, Consented = true, Finished = true, Steps = [result] });
            return result.Outcome == ElevatedOutcome.Failed ? 2 : 0;
        }
        if (reading)
        {
            // A read session (P10, ADR-08): bytes of one device to the requesting FileCat, until it closes the session.
            var read = plan.Steps[0];
            LocalizedText ended;
            try { ended = services.ReadDevice(read.Path!, read.Name!, plan.UserSid, plan.RequesterProcessId); }
            catch (Exception ex) when (IsExpected(ex)) { ended = ConsentMsg.ReadSessionFailedText(ErrorText.ForPeople(ex)); }
            Report(exchange, new ElevationResult { Nonce = plan.Nonce, Consented = true, Finished = true, Steps = [ElevatedStepResult.Of(0, ElevatedOutcome.Committed, ended)] });
            return 0;
        }
        var results = ElevationPlanRunner.Run(plan, exchange.StopRequested,
            steps => Report(exchange, new ElevationResult { Nonce = plan.Nonce, Consented = true, Steps = steps.ToList() }));
        Report(exchange, new ElevationResult
        {
            Nonce = plan.Nonce, Consented = true, Finished = true,
            Stopped = results.Any(r => r.Outcome == ElevatedOutcome.NotRun),
            Steps = results.ToList(),
        });
        return 0;

        int Declined(string nonce)
        {
            Report(exchange, ElevationResult.DeclinedFor(nonce));
            return ElevationBroker.ConsentDeclinedExitCode;
        }

        bool MetadataConsentIsCurrent()
        {
            var now = services.UtcNow();
            return admission!.ConsentIsCurrent && plan!.CreatedUtc <= now && now - plan.CreatedUtc < ElevationPlanCodec.MaxAge;
        }

        INtfsMetadataAdmission? PrepareMetadata(ElevationPlan request)
        {
            try
            {
                if (services.PrepareMetadata is { } prepare) return prepare(request, brokerDirectory);
            }
            catch (Exception error) when (IsExpected(error)) { }
            refusal = ConsentMsg.MetadataNotVerifiedText;
            return null;
        }

        static LocalizedText? VerifyMetadata(INtfsMetadataAdmission approved)
        {
            try { approved.Verify(); return null; }
            catch (Exception error) when (IsExpected(error))
            { return ConsentMsg.MetadataConsentChangedText; }
        }
    }

    private static void Report(BrokerExchange exchange, ElevationResult result)
    {
        // A report that cannot be written makes FileCat say the effect is unknown; it never stops the plan midway.
        try { exchange.WriteResult(result); }
        catch (Exception ex) when (IsExpected(ex)) { }
    }

    /// <summary>
    /// Takes off the language that FileCat puts after the plan, and starts the texts in it. No language is a reason to refuse a
    /// plan: with one that this build does not have, the helper speaks English.
    /// </summary>
    internal static string[] StartLanguage(string[] args, out LanguageDecision decision)
    {
        var (language, remaining, _) = LanguageArguments.Take(args, 4);
        decision = Loc.Start(language, StartKind.Application, ProcessCatalogs.All);
        Loc.IsolationEnabled = true; // The consent is asked in a window. The report holds messages and not their texts.
        Loc.Freeze();
        return remaining;
    }

    internal static bool TryParse(string[] args, out string planPath, out string hash)
    {
        planPath = hash = "";
        if (args.Length != 4 || args[0] != "--plan" || args[2] != "--sha256") return false;
        planPath = args[1];
        hash = args[3];
        return planPath.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) && hash.Length == 64 && hash.All(Uri.IsHexDigit);
    }

    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception
        or InvalidDataException or ArgumentException or NotSupportedException;

    [LibraryImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDllDirectory(string path);
}
