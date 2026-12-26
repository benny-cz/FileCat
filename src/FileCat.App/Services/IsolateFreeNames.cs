using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using FileCat.App.Controls;
using FileCat.Core.Localization;

namespace FileCat.App.Services;

/// <summary>
/// Keeps the marks that hold a value in its place on the screen away from screen readers and from the system
/// (<c>RIGHT_TO_LEFT.md</c> §5.6). Many names repeat a text of a window, which has these marks. They are taken out where the
/// name is set, so that no view has to think of them, and a control whose name Avalonia reads from its own text gets a name
/// without them.
/// </summary>
internal sealed class IsolateFreeNames : AvaloniaObject
{
    private static int s_installed;
    private static readonly ConcurrentDictionary<Type, bool> s_saysItsName = new();

    // What stands here was made from the control's own text. Any other name is the view's, and stays.
    private static readonly AttachedProperty<string?> NameMadeHereProperty =
        AvaloniaProperty.RegisterAttached<IsolateFreeNames, Control, string?>("NameMadeHere");
    private static readonly AttachedProperty<string?> HelpMadeHereProperty =
        AvaloniaProperty.RegisterAttached<IsolateFreeNames, Control, string?>("HelpMadeHere");

    private IsolateFreeNames() { }

    public static void Install()
    {
        if (Interlocked.Exchange(ref s_installed, 1) != 0) return;
        foreach (var property in new[] { AutomationProperties.NameProperty, AutomationProperties.HelpTextProperty, AutomationProperties.ItemStatusProperty })
            property.OverrideMetadata<Control>(new StyledPropertyMetadata<string?>(coerce: (_, text) => text is null ? null : TextDirection.StripIsolates(text)));
        // The system draws a window's title, in its lists of windows too.
        Window.TitleProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            if (window.Title is { } title && TextDirection.StripIsolates(title) is var plain && !ReferenceEquals(plain, title))
                window.SetCurrentValue(Window.TitleProperty, plain);
        });
        ContentControl.ContentProperty.Changed.AddClassHandler<ContentControl>((control, e) =>
            Follow(control, control is ListBoxItem row ? NameOf(row) : TextOf(e.NewValue), AutomationProperties.NameProperty, NameMadeHereProperty));
        ContentPresenter.ChildProperty.Changed.AddClassHandler<ContentPresenter>((presenter, e) =>
        {
            if (presenter.TemplatedParent is ListBoxItem row) FollowDrawn(row, e.NewValue as TextBlock);
        });
        HeaderedContentControl.HeaderProperty.Changed.AddClassHandler<HeaderedContentControl>((control, e) => FollowHeader(control, e.NewValue));
        HeaderedItemsControl.HeaderProperty.Changed.AddClassHandler<HeaderedItemsControl>((control, e) => FollowHeader(control, e.NewValue));
        HeaderedSelectingItemsControl.HeaderProperty.Changed.AddClassHandler<HeaderedSelectingItemsControl>((control, e) => FollowHeader(control, e.NewValue));
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, e) =>
            Follow(control, e.NewValue as string, AutomationProperties.HelpTextProperty, HelpMadeHereProperty));
    }

    private static string? TextOf(object? content) => content is LocalizedText text ? text.ToString() : content as string;

    // What Avalonia calls a row of a list: the text that a template drew for its item, else what the item says of itself. The
    // latter is read once here, so an item that changes while it is shown says it without marks.
    private static string? NameOf(ListBoxItem row) => row.Presenter?.Child is TextBlock drawn ? drawn.Text
        : TextOf(row.Content) ?? (row.Content is { } item and not Visual && SaysItsName(item) ? item.ToString() : null);

    private static void FollowDrawn(ListBoxItem row, TextBlock? drawn)
    {
        Follow(row, NameOf(row), AutomationProperties.NameProperty, NameMadeHereProperty);
        if (drawn is not null)
            drawn.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty && ReferenceEquals(row.Presenter?.Child, drawn))
                    Follow(row, drawn.Text, AutomationProperties.NameProperty, NameMadeHereProperty);
            };
    }

    // The form that the compiler gives a record lists its fields, which no row is called.
    private static bool SaysItsName(object item) => s_saysItsName.GetOrAdd(item.GetType(), static (_, item) =>
        ((Func<string?>)item.ToString).Method is { } form && form.DeclaringType != typeof(object)
            && !form.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false), item);

    // Avalonia takes the mark of an access key out of a header, and so does the name that stands for it.
    private static void FollowHeader(Control control, object? header) => Follow(control, TextOf(header) is { } text
        && !ReferenceEquals(TextDirection.StripIsolates(text), text) ? AccessibleText.From(text) : null,
        AutomationProperties.NameProperty, NameMadeHereProperty, isPlain: true);

    private static void Follow(Control control, string? text, StyledProperty<string?> target, StyledProperty<string?> madeHere, bool isPlain = false)
    {
        string? made = control.GetValue(madeHere), current = control.GetValue(target);
        if (made is not null && made != current) made = null; // The view has given it another one since.
        string? plain = text is null || isPlain ? text : TextDirection.StripIsolates(text);
        if (plain is not null && (isPlain || !ReferenceEquals(plain, text)))
        {
            if (made is null && !string.IsNullOrEmpty(current)) return;
            control.SetValue(madeHere, plain);
            control.SetValue(target, plain);
            return;
        }
        if (made is not null) control.ClearValue(target);
        control.ClearValue(madeHere);
    }
}
