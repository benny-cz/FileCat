namespace FileCat.Terminal;

/// <summary>
/// A terminal that honours mouse tracking but neither of the report formats the toolkit asks for (SGR 1006, URXVT 1015),
/// such as GNU screen before 5.0, reports the mouse in the X10 form: <c>ESC [ M</c> and three bytes, the button and the
/// column and row, each plus 32. Terminal.Gui 2.6.0 swallows the <c>ESC [ M</c> but passes the three bytes on as typed
/// keys, so a pointer drifting over the screen typed letters such as <c>C</c>, <c>j</c> or <c>k</c> (Cancel job, Keep both,
/// and C opens the Actions menu) into a decision. <see cref="MouseReportWatch"/> starts a report when the toolkit's parser
/// holds <c>ESC [ M</c>; the key handler drops the three bytes that follow it. The toolkit's input processor hands the
/// parser one character at a time, so each report's bytes follow its mark; a whole read parsed at once marks a press and
/// its release before any of their six bytes is handled. Each prefix adds three bytes to drop, which covers both orders
/// (the third review's H1, where only the release's bytes were dropped and the press's space marked a row).
/// A key that comes later than the window is typed as usual.
/// </summary>
internal sealed class X10MouseReportFilter
{
    private const long WindowMilliseconds = 100;
    private const int MostPending = 3 * 256;
    private readonly Func<long> _clock;
    private int _pending;
    private long _startedAt;

    internal X10MouseReportFilter(Func<long>? clock = null) => _clock = clock ?? (() => Environment.TickCount64);

    /// <summary>An <c>ESC [ M</c> prefix arrived: three more characters to come are its report.</summary>
    internal void Begin()
    {
        long now = _clock();
        if (now - _startedAt > WindowMilliseconds) _pending = 0;
        _pending = Math.Min(_pending + 3, MostPending);
        _startedAt = now;
    }

    /// <summary>
    /// Whether the key handler drops this key: the empty key that the prefix itself raises (it does not count as a report
    /// byte), or a byte of the report that just began. A key without a code that brings text is typed text that no key made.
    /// </summary>
    internal bool Drops(global::Terminal.Gui.Input.Key key) =>
        key.KeyCode == global::Terminal.Gui.Drivers.KeyCode.Null && key.AssociatedText.Length == 0 || Consume();

    /// <summary>True when this key is a byte of the report that just began; it is then consumed, never typed.</summary>
    internal bool Consume()
    {
        if (_pending == 0) return false;
        if (_clock() - _startedAt > WindowMilliseconds)
        {
            _pending = 0;
            return false;
        }
        _pending--;
        return true;
    }
}
