using System.Text;
using FileCat.App.Messages;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;

namespace FileCat.App.Services;

internal static class PermissionOperationReport
{
    internal static LocalizedText PropagationScope => ReportTextMsg.WindowsMayUpdateInheritingDescendantsText;

    internal static void Write(JobState state, PermissionScope? scope, int planned, IReadOnlyList<PermissionResult> results, Action<string> line,
        PermissionTreeSummary? tree = null, string? treeTemplate = null, bool serverPath = false)
    {
        line(ReportTextMsg.FileCatPermissionsAndOwnership);
        if (Fmt.LanguageLine() is { } language) line(language);
        line(Fmt.Parts(ReportTextMsg.OperationStateText, state.Describe()));
        if (serverPath) line(ReportTextMsg.VerificationSftpServerPath);
        bool propagation = scope == PermissionScope.NativePropagation;
        if (propagation)
        {
            line(ReportTextMsg.ScopeWindowsInheritancePropagation);
            line(PropagationScope);
            if (results.Count == 0) line(ReportTextMsg.AwaitingSelectedRootResult);
        }
        else
        {
            if (tree is { } summary)
                foreach (LocalizedText detail in TreeScopeLines(summary, scope, treeTemplate)) line(detail);
            line(Fmt.Parts(ReportTextMsg.ReviewedObjectsText, ReportValues.Count(planned)));
            foreach (var group in results.GroupBy(result => result.Verdict)) line(Fmt.Parts(Describe(group.Key), ReportValues.Count(group.Count())));
            if (results.Count < planned) line(Fmt.Parts(ReportTextMsg.AwaitingResultText, ReportValues.Count(planned - results.Count)));
        }
        foreach (var result in results)
        {
            line(string.Empty);
            line(propagation ? DescribePropagation(result) : Fmt.Parts(ReportTextMsg.ObjectNumberText(result.SourceIndex + 1), Describe(result.Verdict)));
            if (tree is not null && result.Detail is { IsEmpty: false } observed) line(observed);
            foreach (var component in result.Components)
            {
                line(Fmt.Parts(Heading(component.Section), Describe(component.Verdict), PermissionWords.Verification(component.Verification, propagation),
                    component.NativeError is int error ? ReportTextMsg.NativeCodeText(error) : null));
                if (tree is not null && component.Detail is { IsEmpty: false } detail && detail != result.Detail) line(detail);
            }
        }
    }

    internal static string Interrupted(InterruptedJob job)
    {
        var report = new StringBuilder();
        void Line(string value) => report.AppendLine(value);
        Line(ReportTextMsg.InterruptedPermissionsAndOwnership);
        if (Fmt.LanguageLine() is { } language) Line(language);
        Line(ReportTextMsg.JournalStarted(job.CreatedUtc.ToLocalTime()));
        Line(ReportTextMsg.InspectObjectsCurrentPermissions);
        if (job.PermissionReview is not { } history) return report.ToString();
        if (history.ServerPath) Line(ReportTextMsg.VerificationSftpServerPathReopen);
        if (history.Damaged) Line(ReportTextMsg.JournalIncompleteOrDamagedEvidence);
        bool propagation = history.Scope == PermissionScope.NativePropagation;
        if (propagation)
        {
            Line(ReportTextMsg.ScopeWindowsInheritancePropagation);
            Line(PropagationScope);
            if (history.Damaged || history.Calls.Any(call => call.Outcome is null or PermissionVerdict.Verified or
                    PermissionVerdict.AppliedWithFolderDrift or PermissionVerdict.Partial or PermissionVerdict.Uncertain))
                Line(ReportTextMsg.DescendantEffectsUnverified);
        }
        else if (history.Scope is null) Line(ReportTextMsg.VerificationScopeNotRecovered);
        else
        {
            if (history.Tree is { } summary)
                foreach (LocalizedText detail in TreeScopeLines(summary, history.Scope, history.TreeTemplate)) Line(detail);
            Line(Fmt.Parts(ReportTextMsg.ReviewedObjectsText, ReportValues.Count(job.SourceCount)));
        }
        foreach (var root in history.ObjectVerdicts.OrderBy(entry => entry.Key))
            Line(Fmt.Parts(Subject(root.Key), Describe(root.Value)));
        foreach (var call in history.Calls)
            Line(Fmt.Parts(Subject(call.Target), Heading(call.Section), call.Outcome is { } outcome ? Describe(outcome) : ReportTextMsg.CallOutcomeUnknownText,
                call.NativeError is { } error ? ReportTextMsg.NativeCodeText(error) : null));
        return report.ToString();

        LocalizedText Subject(int index) => propagation ? ReportTextMsg.SelectedRootText : ReportTextMsg.ObjectNumberText(index + 1);
    }

    internal static IEnumerable<LocalizedText> TreeScopeLines(PermissionTreeSummary tree, PermissionScope? scope = null, string? template = null)
    {
        yield return scope == PermissionScope.ResetTree ? ReportTextMsg.ScopeResetAccessAclsText
            : scope == PermissionScope.ReviewedTree && template is not null ? ReportTextMsg.ScopeRefreshInheritedAccessRulesText
            : ReportTextMsg.ScopeCapturedTreeText(tree.Roots);
        if (template is not null) yield return Fmt.Parts(ReportTextMsg.AclSourceText, ReportValues.LocalPath(template));
        if (tree.InaccessibleBranches > 0) yield return Fmt.Parts(ReportTextMsg.UnreadableOrUnverifiedEntriesText, ReportValues.Count(tree.InaccessibleBranches));
        if (tree.ExcludedEntries > 0) yield return Fmt.Parts(ReportTextMsg.ExcludedLinksSpecialFilesMountPointsText, ReportValues.Count(tree.ExcludedEntries));
        if (tree.Aliases > 0) yield return Fmt.Parts(ReportTextMsg.AdditionalCapturedHardLinkNamesText, ReportValues.Count(tree.Aliases));
        if (tree.ProtectedEntries > 0) yield return Fmt.Parts(ReportTextMsg.ProtectedEntriesExcludedText, ReportValues.Count(tree.ProtectedEntries));
    }

    internal static LocalizedText DescribePropagation(PermissionResult? root)
    {
        if (root is null) return PropagationScope;
        return root.Components.Any(component => component.NativeCall is not null)
            ? ReportTextMsg.SelectedRootDescendantsUnverifiedText(Describe(root.Verdict))
            : Fmt.Parts(ReportTextMsg.SelectedRootText, Describe(root.Verdict));
    }

    /// <summary>A verdict in words, shared with the terminal (<see cref="PermissionWords"/>).</summary>
    internal static LocalizedText Describe(PermissionVerdict verdict) => PermissionWords.Verdict(verdict);

    /// <summary>The parts of the permissions that a call covered, at the start of a line: "Access", "Owner, Group".</summary>
    private static LocalizedText Heading(PermissionSections sections)
    {
        var names = new List<LocalizedText>();
        for (var part = PermissionSections.Owner; part <= PermissionSections.FileCapabilities; part = (PermissionSections)((int)part << 1))
        {
            if ((sections & part) == 0) continue;
            names.Add(ReportTextMsg.PermissionSectionHeadingText(part));
            sections &= ~part;
        }
        // Parts that a newer FileCat recorded are said with their bits, and a call that covered none says so.
        if (names.Count == 0 || sections != PermissionSections.None) names.Add(PermissionWords.Sections(sections));
        return Fmt.List(names, ListKind.Plain);
    }
}
