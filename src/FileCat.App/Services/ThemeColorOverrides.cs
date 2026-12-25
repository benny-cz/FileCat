using FileCat.App.Messages;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Services;

/// <summary>Applies validated semantic token changes to a copy; shipped ThemePalette instances remain immutable.</summary>
internal static class ThemeColorOverrides
{
    internal static ThemePalette Apply(ThemePalette palette, IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is null || overrides.Count == 0) return palette;
        foreach (var (token, color) in overrides)
        {
            if (!AppearanceCustomizationPolicy.ColorTokens.Contains(token) || !AppearanceCustomizationPolicy.ValidColor(color))
                throw Unsupported();
            palette = token switch
            {
                "Window" => palette with { Window = color },
                "Panel" => palette with { Panel = color },
                "PanelInactive" => palette with { PanelInactive = color },
                "Header" => palette with { Header = color },
                "Text" => palette with { Text = color },
                "TextMuted" => palette with { TextMuted = color },
                "TextDim" => palette with { TextDim = color },
                "TextDirectory" => palette with { TextDirectory = color },
                "TextArchive" => palette with { TextArchive = color },
                "TextExecutable" => palette with { TextExecutable = color },
                "TextLink" => palette with { TextLink = color },
                "TextMarked" => palette with { TextMarked = color },
                "MarkedBackground" => palette with { MarkedBackground = color },
                "FocusBackground" => palette with { FocusBackground = color },
                "FocusText" => palette with { FocusText = color },
                "FocusBorder" => palette with { FocusBorder = color },
                "FocusInactiveBorder" => palette with { FocusInactiveBorder = color },
                "ActiveAccent" => palette with { ActiveAccent = color },
                "TargetAccent" => palette with { TargetAccent = color },
                "GridLine" => palette with { GridLine = color },
                "HeaderText" => palette with { HeaderText = color },
                "KeyBarBackground" => palette with { KeyBarBackground = color },
                "KeyBarKey" => palette with { KeyBarKey = color },
                "KeyBarLabel" => palette with { KeyBarLabel = color },
                "StatusBackground" => palette with { StatusBackground = color },
                "Warning" => palette with { Warning = color },
                "Error" => palette with { Error = color },
                "Success" => palette with { Success = color },
                "Progress" => palette with { Progress = color },
                "Card" => palette with { Card = color },
                "Border" => palette with { Border = color },
                "Backdrop" => palette with { Backdrop = color },
                "FolderIcon" => palette with { FolderIcon = color },
                "FileIcon" => palette with { FileIcon = color },
                "ArchiveIcon" => palette with { ArchiveIcon = color },
                "DriveIcon" => palette with { DriveIcon = color },
                "ExecIcon" => palette with { ExecIcon = color },
                "ImageIcon" => palette with { ImageIcon = color },
                "CodeIcon" => palette with { CodeIcon = color },
                "ChangedByte" => palette with { ChangedByte = color },
                "SearchHit" => palette with { SearchHit = color },
                "MenuBackground" => palette with { MenuBackground = color },
                "IconTint" => palette with { IconTint = color },
                "TextCompressed" => palette with { TextCompressed = color },
                "TextEncrypted" => palette with { TextEncrypted = color },
                _ => throw Unsupported(),
            };
        }
        return palette;
    }

    private static ArgumentException Unsupported()
    {
        var text = ServicesMsg.UnsupportedColorTokenText;
        return Fault.Attach(new ArgumentException(text.ToString(), "overrides"), text);
    }
}
