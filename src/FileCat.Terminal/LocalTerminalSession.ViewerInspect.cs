using FileCat.Core.Commands;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private bool _viewerInspectMode;
    private bool _viewerInspectBusy;
    private InspectionLine[]? _viewerInspectLines;

    /// <summary>How many columns of a wide table are scrolled off to the left.</summary>
    private int _viewerInspectPan;

    /// <summary>Whether the last frame had a table wider than the screen on it: Left and Right pan only then.</summary>
    private bool _viewerInspectCanPan;
    private LocalizedText? _viewerInspectProblem;
    private CancellationTokenSource? _viewerInspectStop;
    private int _viewerInspectGeneration;

    private void OpenViewerInspect(TerminalContentViewer viewer)
    {
        CloseViewerInspect();
        _viewerInspectMode = true;
        _viewerInspectBusy = true;
        _detailOffset = 0;
        int inspectGeneration = _viewerInspectGeneration;
        int viewerGeneration = _viewerGeneration;
        var stop = _viewerInspectStop = new CancellationTokenSource();
        _ = Task.Run(() =>
        {
            InspectionLine[]? lines = null;
            LocalizedText? problem = null;
            try
            {
                InspectionReport? report = viewer.Inspect(stop.Token);
                if (report is null) problem = NoStaticFacts;
                else
                {
                    // Inspectors bound their input reads. Keep the rendered report bounded as well. The lines say which
                    // are table rows, which this page keeps whole rather than wrapped (the thirteenth review).
                    var all = report.ToLines(StaticFact);
                    lines = all.Take(256).ToArray();
                    if (all.Count > lines.Length)
                        lines = [.. lines, new InspectionLine(ViewersMsg.MoreReportLinesOmittedFromThisText, InspectionLineKind.Text)];
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ErrorText.ForPeople(ex); }
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (_disposed || !_viewerInspectMode || !ReferenceEquals(_viewer, viewer) ||
                        inspectGeneration != _viewerInspectGeneration || viewerGeneration != _viewerGeneration) return;
                    _viewerInspectLines = lines;
                    _viewerInspectProblem = problem;
                    _viewerInspectBusy = false;
                    if (ReferenceEquals(_viewerInspectStop, stop)) _viewerInspectStop = null;
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, stop.Dispose)) stop.Dispose();
        });
    }

    private void CloseViewerInspect()
    {
        ++_viewerInspectGeneration;
        var stop = _viewerInspectStop;
        _viewerInspectStop = null;
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
        _viewerInspectMode = false;
        _viewerInspectBusy = false;
        _viewerInspectLines = null;
        _viewerInspectProblem = null;
        _detailOffset = 0;
        _viewerInspectPan = 0;
        _viewerInspectCanPan = false;
    }

    private static LocalizedText NoStaticFacts => ViewersMsg.NoStaticFactsText;

    private void ViewerInspectKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key is "Escape" or "I") { CloseViewerInspect(); return; }
        if (key.Key == "R" && _viewer is { } viewer) { OpenViewerInspect(viewer); return; }
        // The rows the page draws (5 to _height - 3): a longer step skipped two lines of every page (the twelfth review).
        int page = Math.Max(1, _height - 7);
        switch (key.Key)
        {
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); break;
            case "Down": _detailOffset++; break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - page); break;
            case "PageDown": _detailOffset += page; break;
            case "Home": _detailOffset = 0; break;
            case "End": _detailOffset = int.MaxValue; break;
            // A table wider than the screen pans 16 columns at a time, as the viewer and the diff do.
            // Only while a wide table is on screen: a Right with none stored a pan that moved a later table unseen.
            case "Left" when _viewerInspectCanPan: _viewerInspectPan = Math.Max(0, _viewerInspectPan - 16); break;
            case "Right" when _viewerInspectCanPan: _viewerInspectPan += 16; break;
        }
    }

    private void DrawViewerInspect(TerminalFrame frame)
    {
        frame.PutTitle(ViewersMsg.StaticFactsTitleText);
        frame.Put(1, 0, TerminalText.TailCell(TerminalText.BarePathEvidence(_viewer?.Path ?? ""), _width), limit: _width, tone: FrameTone.Target);
        // FileCat's middle dot, which reads "-" in ASCII as on every other page.
        frame.Put(2, 0, ViewersMsg.BoundedFileFactsNoExecutionPixelText, tone: FrameTone.Muted);
        // The facts are read from the same held bytes: a caution about them stays in view here too.
        if (_viewerCaution is { } caution) frame.Put(3, 0, caution, limit: _width, tone: FrameTone.Warning);
        else frame.PutRule(3, 0, Math.Max(1, _width - 1));
        bool pans = false;
        if (_viewerInspectBusy) frame.Put(5, 0, ViewersMsg.ReadingBoundedFactsFromHeldFileText, tone: FrameTone.Muted);
        else if (_viewerInspectProblem is { } problem)
            // A file with no facts to report (plain text) is not a fault.
            DrawDetails(frame, [(problem, problem == NoStaticFacts ? FrameTone.Muted : FrameTone.Warning)], 5, _height - 2);
        else if (_viewerInspectLines is { } lines)
            pans = DrawStaticFacts(frame, lines);
        // Left/Right only where a table is wider than the screen; Home/End as on the other long pages.
        // I and Esc keep one name at every width, "Back" as on the other pages (two names read as two ways out).
        frame.Put(_height - 1, 0, FitKeys(_width, pans ? ViewersMsg.StaticFactsPanningKeys() : ViewersMsg.StaticFactsKeys()), tone: FrameTone.Accent);
    }

    /// <summary>
    /// The facts from row 5 to _height - 3, and below them which lines are shown ("Lines 12-22/276"), so the end of a
    /// long report is visible (the thirteenth review). Returns whether a table is wider than the screen.
    /// </summary>
    private bool DrawStaticFacts(TerminalFrame frame, InspectionLine[] lines)
    {
        int available = Math.Max(1, _width - 1);
        var rows = StaticFactsRows(lines, available).ToList();
        // Each table wider than the screen pans by its own overflow at most: one pan clamped to the widest table had cut a
        // table only slightly too wide down to its last columns (the fifteenth review); one that fits does not pan at all
        // (the fourteenth). A table is a run of table rows.
        var overflow = new int[rows.Count];
        for (int first = 0; first < rows.Count; first++)
        {
            if (!rows[first].Table) continue;
            int last = first;
            while (last + 1 < rows.Count && rows[last + 1].Table) last++;
            int over = rows.Skip(first).Take(last - first + 1).Max(row => row.Text.Width) - available;
            if (over > 0)
                for (int i = first; i <= last; i++) overflow[i] = over;
            first = last;
        }
        int visible = Math.Max(1, _height - 7);
        _detailOffset = Math.Clamp(_detailOffset, 0, Math.Max(0, rows.Count - visible));
        // The pan is what the screen shows: at most the overflow of a wide table now on screen, and none without one. A
        // stored pan beyond that moved a later table unseen, and each Right past an end cost a Left (the sixteenth review).
        int onScreen = 0;
        for (int i = 0; i < visible && _detailOffset + i < rows.Count; i++) onScreen = Math.Max(onScreen, overflow[_detailOffset + i]);
        _viewerInspectPan = Math.Clamp(_viewerInspectPan, 0, onScreen);
        _viewerInspectCanPan = onScreen > 0;
        for (int i = 0; i < visible && _detailOffset + i < rows.Count; i++)
        {
            var (text, tone, table) = rows[_detailOffset + i];
            int pan = Math.Min(_viewerInspectPan, overflow[_detailOffset + i]);
            frame.Put(5 + i, 0, table ? text.Panned(pan, available) : text, limit: _width, tone: tone);
        }
        // The pan is named and counted only while a wide table is on screen: elsewhere nothing moves with it.
        frame.Put(_height - 2, 0, TerminalText.InRow(3, ArchivesMsg.LinePositionsText(Math.Min(rows.Count, _detailOffset + 1),
            Math.Min(rows.Count, _detailOffset + visible), rows.Count),
            _viewerInspectPan > 0 ? ViewersMsg.PannedByText(_viewerInspectPan) : null), tone: FrameTone.Muted);
        return _viewerInspectCanPan;
    }

    /// <summary>
    /// The report's lines as rows of this page. Prose wraps; a table row stays whole for <see cref="TerminalText.PanCells"/>; a field
    /// keeps its value whole, moved under its name when it does not fit beside it ("full (with" / "BIND_NOW)" split one).
    /// </summary>
    private static IEnumerable<(TerminalLine Text, FrameTone Tone, bool Table)> StaticFactsRows(InspectionLine[] lines, int available)
    {
        foreach (var line in lines)
        {
            string text = StaticFactsText(line);
            int lead = text.Length - text.TrimStart(' ').Length;
            switch (line.Kind)
            {
                case InspectionLineKind.TableHeader or InspectionLineKind.TableRule or InspectionLineKind.TableRow:
                    yield return (TerminalLine.OfReport(text), line.Kind == InspectionLineKind.TableRule ? FrameTone.Muted : FrameTone.Default, true);
                    continue;
                case InspectionLineKind.Field when line.ValueColumn > 0 && line.ValueColumn <= text.Length:
                {
                    TerminalLine name = TerminalLine.OfReport(text[..line.ValueColumn]), value = TerminalLine.OfReport(text[line.ValueColumn..]);
                    if (name.Width + value.Width <= available)
                    {
                        yield return (name + value, FrameTone.Default, false);
                        continue;
                    }
                    int hang = Math.Min(lead + 2, Math.Max(0, available - 8));
                    yield return (TerminalLine.OfReport(text[..line.ValueColumn].TrimEnd()), FrameTone.Default, false);
                    foreach (var part in value.Width <= available - hang ? [value] : TerminalText.WordWrap(value, Math.Max(8, available - hang)))
                        yield return (part.Indent(hang), FrameTone.Default, false);
                    continue;
                }
            }
            FrameTone tone = line.Kind switch
            {
                InspectionLineKind.Format => FrameTone.Accent,
                InspectionLineKind.Warning => FrameTone.Warning,
                InspectionLineKind.Title => FrameTone.Target,
                InspectionLineKind.TableMore => FrameTone.Muted,
                _ => FrameTone.Default,
            };
            if (TerminalText.Width(text) <= available)
            {
                yield return (TerminalLine.OfReport(text), tone, false);
                continue;
            }
            int indent = Math.Min(lead + 2, Math.Max(0, available - 8));
            bool first = true;
            foreach (var part in TerminalText.WordWrap(TerminalLine.OfReport(text.TrimStart(' ')), Math.Max(8, available - indent)))
            {
                yield return (part.Indent(first ? lead : indent), tone, false);
                first = false;
            }
        }
    }

    /// <summary>A text of the report: what comes from the file is escaped, the inspector's own words and numbers stay as they are.</summary>
    private static string StaticFact(LocalizedText text) =>
        TerminalEvidence.WithValues(text, Loc.Language.IsRightToLeft ? TerminalText.EvidenceAsRead : TerminalText.Evidence).ToString();

    /// <summary>A line's text, with the inspector's own tokens put in ASCII for a LANG=C terminal; the file's own are escaped already.</summary>
    internal static string StaticFactsText(InspectionLine report)
    {
        string line = report.Text;
        // The Linux console's font lacks these glyphs too (spec §3.9).
        if (TerminalText.AsciiOnly || TerminalGlyphs.LinuxConsole)
        {
            // Translate only known inspector-owned tokens; unknown Unicode in held metadata stays escaped evidence. The
            // report's title separator reads "-", as FileCat's middle dot does on every other page.
            if (report.Kind == InspectionLineKind.Format) line = line.Replace(" · ", " - ", StringComparison.Ordinal);
            if (line.StartsWith("⚠ ", StringComparison.Ordinal)) line = "! " + line[2..];
            if (report.Key is InspectionSection.Keys.Dimensions or InspectionSection.Keys.Resolution)
                line = line.Replace(" × ", " x ", StringComparison.Ordinal);
            if (report.Key == InspectionSection.Keys.Video)
            {
                // Video codec names can come from the file. Only the inspector's trailing numeric size is ours.
                int sizeSeparator = line.LastIndexOf(" × ", StringComparison.Ordinal);
                if (sizeSeparator > 0 && char.IsAsciiDigit(line[sizeSeparator - 1]) &&
                    line[(sizeSeparator + 3)..].Length > 0 &&
                    line[(sizeSeparator + 3)..].All(char.IsAsciiDigit))
                    // l10n: technical (the sign between a width and a height, in ASCII)
                    line = line[..sizeSeparator] + " x " + line[(sizeSeparator + 3)..];
            }
            if (report.Key == InspectionSection.Keys.Orientation)
                line = line.Replace("°", " " + ViewersMsg.DegreesWord, StringComparison.Ordinal);
            if (report.Key == InspectionSection.Keys.Encoding && line.EndsWith("µ-law", StringComparison.Ordinal))
                // l10n: technical (the name of an audio format, in ASCII)
                line = line[..^"µ-law".Length] + "mu-law";
            // The inspector's one range of versions, "3 (Android 1–3)"; a level that is no number is the file's own text.
            if (report.Key is InspectionSection.Keys.MinimumSdk or InspectionSection.Keys.TargetSdk &&
                report.ValueColumn is >= 0 and var value && value < line.Length && char.IsAsciiDigit(line[value]))
                line = line.Replace('–', '-');
            if (line.Length > 0 && line.All(c => c is '─' or ' ')) line = line.Replace('─', '-');
        }
        return line;
    }
}
