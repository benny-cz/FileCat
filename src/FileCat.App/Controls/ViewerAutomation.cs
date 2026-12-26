using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using FileCat.App.Messages;
using FileCat.Core.Localization;

namespace FileCat.App.Controls;

/// <summary>
/// The control type of a read-only document view. Avalonia 12.1's AT-SPI role table is one off from the specification
/// between roles 81 and 114, so a Document reached Orca as a heading. On Linux the views are read-only entries, the
/// nearest role that table gets right; elsewhere they stay documents.
/// </summary>
internal static class DocumentRole
{
    internal static AutomationControlType ControlType => OperatingSystem.IsLinux() ? AutomationControlType.Edit : AutomationControlType.Document;
}

/// <summary>
/// The text viewer as a read-only document (TV-10). Its value is the selection, or the visible rows when nothing
/// is selected, so a screen reader can read what is on screen; scrolling raises a value change.
/// </summary>
internal sealed class TextViewerAutomationPeer(TextViewer owner) : ControlAutomationPeer(owner), IValueProvider
{
    private string? _announced = owner.SemanticValue;
    private LocalizedText _status = owner.SemanticStatus;
    protected override AutomationControlType GetAutomationControlTypeCore() => DocumentRole.ControlType;

    [return: Technical]
    protected override string GetClassNameCore() => "TextViewer";

    protected override string? GetNameCore() => AutomationProperties.GetName(owner) is { Length: > 0 } name ? name : ControlsMsg.TextViewerName;

    protected override bool IsKeyboardFocusableCore() => true;

    public bool IsReadOnly => true;

    public string? Value => owner.SemanticValue;
    protected override string? GetHelpTextCore() => owner.SemanticStatus;
    protected override string? GetItemStatusCore() => owner.SemanticStatus;

    public void SetValue(string? value) => throw Fault.New<InvalidOperationException>(ControlsMsg.ViewerReadOnlyText);

    public void AnnounceContent()
    {
        var value = Value;
        var status = owner.SemanticStatus;
        var previousValue = _announced;
        var previousStatus = _status;
        _announced = value; _status = status;
        if (value != previousValue) RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previousValue, value);
        if (Value != value || owner.SemanticStatus != status) return;
        if (status != previousStatus)
        {
            RaisePropertyChangedEvent(AutomationElementIdentifiers.HelpTextProperty, previousStatus.ToString(), status.ToString());
            if (Value != value || owner.SemanticStatus != status) return;
            RaisePropertyChangedEvent(AutomationElementIdentifiers.ItemStatusProperty, previousStatus.ToString(), status.ToString());
        }
    }
}

/// <summary>The hex view as a read-only document whose value describes the cursor byte and its row.</summary>
internal sealed class HexViewAutomationPeer(HexView owner) : ControlAutomationPeer(owner), IValueProvider
{
    private string? _announced = owner.DescribeCursor();
    private LocalizedText _status = owner.SemanticStatus;

    protected override AutomationControlType GetAutomationControlTypeCore() => DocumentRole.ControlType;

    [return: Technical]
    protected override string GetClassNameCore() => "HexView";

    protected override string? GetNameCore() => AutomationProperties.GetName(owner) is { Length: > 0 } name ? name : ControlsMsg.HexViewName;

    protected override bool IsKeyboardFocusableCore() => true;

    public bool IsReadOnly => true;

    public string? Value => owner.DescribeCursor();
    protected override string? GetHelpTextCore() => owner.SemanticStatus;
    protected override string? GetItemStatusCore() => owner.SemanticStatus;

    public void SetValue(string? value) => throw Fault.New<InvalidOperationException>(ControlsMsg.HexViewReadOnlyText);

    public void AnnounceCursor()
    {
        var value = Value;
        var status = owner.SemanticStatus;
        var previousValue = _announced;
        var previousStatus = _status;
        _announced = value; _status = status;
        if (value != previousValue) RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previousValue, value);
        if (Value != value || owner.SemanticStatus != status) return;
        if (status != previousStatus)
        {
            RaisePropertyChangedEvent(AutomationElementIdentifiers.HelpTextProperty, previousStatus.ToString(), status.ToString());
            if (Value != value || owner.SemanticStatus != status) return;
            RaisePropertyChangedEvent(AutomationElementIdentifiers.ItemStatusProperty, previousStatus.ToString(), status.ToString());
        }
    }
}

/// <summary>Bounded, read-only semantics for the drawn binary comparison surface.</summary>
internal sealed class HexCompareViewAutomationPeer(HexCompareView owner) : ControlAutomationPeer(owner), IValueProvider
{
    private string? _announced = owner.SemanticValue;

    protected override AutomationControlType GetAutomationControlTypeCore() => DocumentRole.ControlType;
    [return: Technical]
    protected override string GetClassNameCore() => "HexCompareView";
    protected override string? GetNameCore() => AutomationProperties.GetName(owner) is { Length: > 0 } name ? name : ControlsMsg.BytesOfBothFiles;
    protected override bool IsKeyboardFocusableCore() => true;
    public bool IsReadOnly => true;
    public string? Value => owner.SemanticValue;
    public void SetValue(string? value) => throw Fault.New<InvalidOperationException>(ControlsMsg.ComparisonReadOnlyText);

    public void AnnounceSelection()
    {
        var value = Value;
        if (value == _announced) return;
        var previous = _announced;
        _announced = value;
        RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previous, value);
    }
}
