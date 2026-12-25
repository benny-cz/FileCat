using System.Text.Json.Nodes;
using FileCat.Core.Localization;

namespace FileCat.Core.State;

/// <summary>One reviewed, bounded appearance packet. V1 remains readable for older copied text.</summary>
public abstract class AppearanceTransfer
{
    public const int MaxCharacters = AppearanceTransferV2.MaxCharacters;

    public abstract string Encode();
    public abstract void ApplyTo(AppSettings settings);
    public abstract IReadOnlyList<LocalizedText> DescribeChanges(AppSettings before);
    internal abstract void Patch(JsonObject settings);

    public static bool TryParse(string? text, IReadOnlyList<string> themes, out AppearanceTransfer? transfer)
    {
        transfer = null;
        if (text is null || text.Length > MaxCharacters) return false;
        if (AppearanceTransferV2.TryParse(text, out var current))
        {
            transfer = current;
            return true;
        }
        if (AppearanceTransferV1.TryParse(text, themes, out var legacy))
        {
            transfer = legacy;
            return true;
        }
        return false;
    }
}
