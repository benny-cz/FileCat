namespace FileCat.Core.State;

/// <summary>The part of a panel highlight rule that a check refuses.</summary>
public enum PanelRuleField
{
    /// <summary>No single part: the rule's identity or its name.</summary>
    None,
    Glob,
    Extension,
    Attribute,
    Kind,
    Background,
    IconColor,
    NameColor,
}
