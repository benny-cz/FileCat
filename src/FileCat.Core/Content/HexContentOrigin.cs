using System.Collections.Immutable;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Content;

public enum HexEfsOriginState { Unknown, NotEfs, Efs }

/// <summary>Actual input metadata, not the source name/identity asserted inside an imported patch document.</summary>
public sealed record HexContentContributor(string InputPath, string? Identity, HexEfsOriginState Protection)
{
    // l10n: technical (a placeholder for a missing name, which nothing shows)
    public static HexContentContributor Unknown { get; } = new("Unestablished input", null, HexEfsOriginState.Unknown);
}

public interface IHexContentOrigin
{
    HexContentContributor CaptureHexOrigin();
}

/// <summary>Ranges and their conservative contributor union frozen under the same overlay lock.</summary>
public sealed record HexSaveSnapshot(IReadOnlyList<HexPatchRange> Ranges, ImmutableArray<HexContentContributor> Contributors)
{
    public void RequireUnprotectedOutput(HexInPlaceKind kind)
    {
        if (UnprotectedOutputProblem(kind) is { } problem) throw Fault.New<IOException>(problem);
    }

    public LocalizedText? UnprotectedOutputProblem(HexInPlaceKind kind) =>
        Contributors.IsDefaultOrEmpty || Contributors.Any(contributor => contributor.Protection != HexEfsOriginState.NotEfs || string.IsNullOrEmpty(contributor.Identity))
            ? ContentMsg.InPlaceSavingUnavailableForProtectedText(kind)
            : null;
}
