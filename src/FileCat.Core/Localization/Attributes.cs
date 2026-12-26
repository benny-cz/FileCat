namespace FileCat.Core.Localization;

// Marks for the analyzer of the localization tool (docs/design/localization/CONVERSION_RULES.md §9). They change nothing at
// run time.

/// <summary>The string is text for people, in the language of the interface. Code does not compare it, search it or store it.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class DisplayTextAttribute : Attribute;

/// <summary>The string is a token, a key or an identifier, never text for people.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.ReturnValue)]
public sealed class TechnicalAttribute : Attribute;

/// <summary>The constants of the class are values that FileCat stores or compares.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TokensAttribute : Attribute;

/// <summary>The member holds names that a file format, a protocol or a system defines and that FileCat shows as they are.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class FormatIdentifiersAttribute : Attribute;
