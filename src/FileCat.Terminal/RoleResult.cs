using FileCat.Core.Localization;
using FileCat.Themes;

namespace FileCat.Terminal;

/// <summary>
/// What a role takes where no color of the theme passes its gates: the theme's plain text, an attribute, or, for a file type,
/// only the marker after its name.
/// </summary>
internal enum RoleFallback { Text, Bold, Chip, Reverse, Marker }

/// <summary>
/// What a painted theme resolved a role to: the name spec §3.4 tabulates it by ("FocusBorder", "Warning nudged #DABB74",
/// "chip"), and the fallback that name stands for, if it is one.
/// </summary>
/// <param name="Token">The file type's color that gave way because it is too close to a state's.</param>
internal readonly record struct RoleResult([Technical] string Name, RoleFallback? Fallback = null, [Technical] string? Token = null)
{
    internal static readonly RoleResult Text = new(nameof(ThemeTokens.Text), RoleFallback.Text);
    internal static readonly RoleResult Bold = new("bold", RoleFallback.Bold);
    internal static readonly RoleResult Chip = new("chip", RoleFallback.Chip);
    internal static readonly RoleResult Reverse = new("reverse", RoleFallback.Reverse);
    internal static readonly RoleResult Marker = new("marker", RoleFallback.Marker);
    internal static readonly RoleResult CursorBar = new("cursor bar");

    /// <summary>The theme's own color.</summary>
    internal static RoleResult Of([Technical] string token) => new(token);

    /// <summary>The theme's color, moved away from the body text's until it stands apart.</summary>
    internal static RoleResult Nudged([Technical] string token, Rgb color) => new(token + " nudged " + color.Hex);

    /// <summary>A file type's color that is too close to a state's: only the marker is left.</summary>
    internal static RoleResult Yields([Technical] string token) => new("marker (" + token + " yields)", RoleFallback.Marker, token);

    /// <summary>A mark's text color on the background of its row.</summary>
    internal static RoleResult On([Technical] string text, [Technical] string background) => new(text + " on " + background);

    /// <summary>A bar in a state's color.</summary>
    internal static RoleResult Bar([Technical] string token) => new(token + " bar");
}
