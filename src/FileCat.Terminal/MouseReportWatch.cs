using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Terminal.Gui.Drivers;

namespace FileCat.Terminal;

/// <summary>
/// Stands in for Terminal.Gui 2.6.0's internal store of the escape sequence its parser is reading, where two kinds of
/// mouse report need FileCat's hand before the toolkit's own mouse check sees them. Every call goes through to the
/// toolkit's store unchanged, except as said here.
/// <list type="bullet">
/// <item>An X10 report (<see cref="X10MouseReportFilter"/>): the parser takes any CSI sequence that ends in M for a mouse
/// report before it asks a key pattern, drops <c>ESC [ M</c> as a report it cannot read and passes the three report
/// bytes on as typed keys. When the store comes to hold exactly <c>ESC [ M</c>, the report is marked so the key handler
/// drops those bytes.</item>
/// <item>The mouse's Back and Forward buttons (buttons 8 and 9, SGR codes 128 and 129 and their modifier and motion
/// variants): the toolkit reads them as a left and a middle button, so Back clicked the row under the pointer. When
/// the store holds such a complete report, its text reads to the parser as a private <c>CSI n ~</c> code instead, which
/// <see cref="LegacyKeyPattern"/> decodes as Alt+Left or Alt+Right (the button's press) or an ignored empty key (its
/// release and motion): the buttons move as Alt+Left and Alt+Right do, and no click reaches the panels.</item>
/// </list>
/// The store and its interface are private to the pinned toolkit, so <see cref="Install"/> reports whether it found
/// them; a test fails if a toolkit update moves them.
/// </summary>
/// <remarks>Not sealed: <see cref="DispatchProxy"/> derives the proxy type from it.</remarks>
internal partial class MouseReportWatch : DispatchProxy
{
    /// <summary>The private codes the extra buttons' reports read as; no terminal sends these keys.</summary>
    internal const int BackCode = 9008, ForwardCode = 9009, IgnoredCode = 9000;

    // ESC [ < button ; column ; row M (press) or m (release): the SGR (1006) form the toolkit asks terminals for.
    private const int ShortestSgrReport = 9;
    private const int LongestSgrReport = 32;

    private object? _store;
    private MethodInfo? _length;
    private MethodInfo? _text;
    private string? _readsAs;

    /// <summary>Where X10 reports are marked; a fresh screen's filter replaces an earlier one. Null marks nothing.</summary>
    internal X10MouseReportFilter? Filter { get; set; }

    [GeneratedRegex(@"^\u001b\[<(\d{1,4});\d{1,5};\d{1,5}([Mm])$", RegexOptions.CultureInvariant)]
    private static partial Regex SgrReport();

    /// <summary>
    /// The text an SGR report reads as for the parser when it is the Back or Forward button's; null for any other report,
    /// which the toolkit reads itself.
    /// </summary>
    internal static string? ExtraButtonReadsAs(string held)
    {
        if (SgrReport().Match(held) is not { Success: true } match ||
            !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int code))
            return null;
        // Bits 4, 8 and 16 are Shift, Meta and Ctrl; 32 is motion while held; 128 marks buttons 8 to 11.
        int button = code & ~(4 | 8 | 16 | 32);
        if (button is not (128 or 129)) return null;
        bool press = match.Groups[2].Value == "M" && (code & 32) == 0;
        int key = !press ? IgnoredCode : button == 128 ? BackCode : ForwardCode;
        return (char)0x1B + "[" + key.ToString(CultureInfo.InvariantCulture) + "~";
    }

    /// <summary>
    /// Put a watch in front of <paramref name="parser"/>'s store of held characters, or point the one already there at
    /// <paramref name="filter"/>. False when the pinned toolkit's store is not where this expects it.
    /// </summary>
    internal static bool Install(IAnsiResponseParser parser, X10MouseReportFilter? filter)
    {
        try
        {
            for (var type = parser.GetType(); type is not null; type = type.BaseType)
            {
                if (type.GetField("_heldContent", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    is not { } field)
                    continue;
                object? store = field.GetValue(parser);
                if (store is MouseReportWatch installed)
                {
                    installed.Filter = filter;
                    return true;
                }
                var storeType = field.FieldType;
                if (store is null || !storeType.IsInterface ||
                    storeType.GetProperty("Length")?.GetMethod is not { } length || length.ReturnType != typeof(int) ||
                    storeType.GetMethod("HeldToString", Type.EmptyTypes) is not { } text || text.ReturnType != typeof(string))
                    return false;
                var watch = (MouseReportWatch)DispatchProxy.Create(storeType, typeof(MouseReportWatch));
                watch._store = store;
                watch._length = length;
                watch._text = text;
                watch.Filter = filter;
                field.SetValue(parser, watch);
                return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or
                                       MemberAccessException or TypeLoadException)
        {
            return false;
        }
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (_readsAs is not null && targetMethod.Name == "HeldToString") return _readsAs;
        object? result = targetMethod.Invoke(_store, BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
        if (targetMethod.Name == "ClearHeld") _readsAs = null;
        else if (targetMethod.Name == "AddToHeld")
        {
            _readsAs = null;
            // Only a character added to the sequence can complete one; the length checks keep the text read rare.
            int held = _length!.Invoke(_store, null) is int count ? count : 0;
            if (held == LegacyKeyPattern.X10MousePrefix.Length)
            {
                if (Filter is { } filter && _text!.Invoke(_store, null) as string == LegacyKeyPattern.X10MousePrefix) filter.Begin();
            }
            else if (held is >= ShortestSgrReport and <= LongestSgrReport && _text!.Invoke(_store, null) is string text &&
                     text[^1] is 'M' or 'm')
                _readsAs = ExtraButtonReadsAs(text);
        }
        return result;
    }
}
