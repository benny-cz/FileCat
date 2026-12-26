using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Platform.Windows;

namespace FileCat.Terminal;

/// <summary>Creates one absent HKCU value through the same typed bytes and job guard as the desktop.</summary>
internal sealed partial class LocalTerminalSession
{
    private static readonly uint[] RegistryNewTypes = [1, 4, 3]; // REG_SZ, REG_DWORD, REG_BINARY.
    private sealed record RegistryNewValueDraft(ListingModel Listing, Location Parent, int Generation, string Name);
    private RegistryNewValueDraft? _registryNewValue;
    private RegistryValueSnapshot? _registryNewDesired;
    private string? _registryNewDigest;
    private LocalizedText? _registryNewProblem;
    private int _registryNewTypeIndex;

    private bool RegistryNewValueCurrent(RegistryNewValueDraft draft) =>
        !_disposed && !_exitWhenIdle && !_foregroundLost && RegistryHkcuWritable(draft.Parent) &&
        ReferenceEquals(Active, draft.Listing) && Active.Location == draft.Parent &&
        Active.Generation == draft.Generation && Active.State == ListingState.Complete &&
        !Active.IsRefreshing && Active.Issues.Count == 0;

    private void OpenRegistryNewValue()
    {
        if (!RegistryHkcuWritable(Active.Location))
        { _status = RegistryMsg.NewRegistryValuesAvailableUnderHkcuText; return; }
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = RegistryMsg.WaitToCreateValueText(ReadAgainChord); return; }
        CloseRegistryNewValue();
        _registryNewValue = new RegistryNewValueDraft(Active, Active.Location!, Active.Generation, "");
        _registryNewTypeIndex = 0;
        _field.Set("", 255);
        _page = Page.RegistryNewValueName;
    }

    private static LocalizedText? RegistryNewValueNameProblem(string name)
    {
        if (name.Length > 255) return RegistryMsg.ThisTerminalReviewAcceptsAtMost255Text;
        if (name.Contains('\0')) return RegistryMsg.RegistryValueNameCannotContainNulText;
        return TerminalText.ControlNameProblem(name);
    }

    private static LocalizedText? RegistryNewValueTargetProblem(Location parent, string name)
    {
        try
        {
            using var key = WindowsRegistryProvider.Open(parent, writable: false);
            return RegistryRaw.ReadIfPresent(key, name, RegistryRaw.PreviewLimit) is null ? null :
                RegistryMsg.ValueWithThisNameAlreadyExistsText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or System.Security.SecurityException)
        { return RegistryMsg.ParentOrValueNotCheckedText(ErrorText.ForPeople(ex)); }
    }

    private void RegistryNewValueNameKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseRegistryNewValue(); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryNewValue is not { } draft) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = RegistryMsg.RegistryListingChangedEscReadItText(); return; }
            string name = FieldText;
            _registryNewProblem = RegistryNewValueNameProblem(name) ?? RegistryNewValueTargetProblem(draft.Parent, name);
            if (_registryNewProblem is not null) return;
            _registryNewValue = draft with { Name = name };
            _field.Set("", 1024);
            _page = Page.RegistryNewValueData;
            return;
        }
        if (Edit(key, text)) _registryNewProblem = null;
    }

    private void RegistryNewValueDataKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (_registryNewValue is { } draft) _field.Set(draft.Name, 255);
            _registryNewProblem = null;
            _page = Page.RegistryNewValueName;
            return;
        }
        if (key == new KeyChord("Tab", KeyMods.None))
        { _registryNewTypeIndex = (_registryNewTypeIndex + 1) % RegistryNewTypes.Length; _registryNewProblem = null; return; }
        if (key == new KeyChord("Tab", KeyMods.Shift))
        { _registryNewTypeIndex = (_registryNewTypeIndex + RegistryNewTypes.Length - 1) % RegistryNewTypes.Length;
            _registryNewProblem = null; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (_registryNewValue is not { } draft) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = RegistryMsg.RegistryListingChangedEscTwiceReadItText(); return; }
            uint type = RegistryNewTypes[_registryNewTypeIndex];
            if (!RegistryValueCodec.TryParse(type, FieldText, rawHex: type == 3, out var bytes, out var error))
            { _registryNewProblem = error; return; }
            if (type == 1 && !string.Equals(Encoding.Unicode.GetString(bytes.AsSpan(0, bytes.Length - 2)),
                    FieldText, StringComparison.Ordinal))
            { _registryNewProblem = RegistryMsg.TextContainsInvalidUnicodeCharacterCannotText; return; }
            _registryNewDesired = new RegistryValueSnapshot(type, bytes);
            _registryNewDigest = Convert.ToHexString(SHA256.HashData(bytes));
            _registryNewProblem = null;
            _detailOffset = 0;
            _page = Page.RegistryNewValueReview;
            return;
        }
        if (Edit(key, text)) _registryNewProblem = null;
    }

    private void RegistryNewValueReviewKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _registryNewProblem = null; _page = Page.RegistryNewValueData; return; }
        int step = DetailStep(_height - 7);
        switch (key.Key)
        {
            case "Up": _detailOffset = Math.Max(0, _detailOffset - 1); return;
            case "Down": _detailOffset++; return;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - step); return;
            case "PageDown": _detailOffset += step; return;
            case "Home": _detailOffset = 0; return;
            case "End": _detailOffset = int.MaxValue; return;
        }
        if (key.Key != "Y" || !CanAccept) return;
        lock (_admission)
        {
            if (_registryNewValue is not { } draft || _registryNewDesired is not { } desired) return;
            if (!RegistryNewValueCurrent(draft))
            { _registryNewProblem = RegistryMsg.RegistryListingChangedEscBackReviewText(); return; }
            _registryNewProblem = RegistryNewValueNameProblem(draft.Name) ??
                RegistryNewValueTargetProblem(draft.Parent, draft.Name);
            if (_registryNewProblem is not null) return;
            var change = new RegistryChange(RegistryAction.SetValue, draft.Parent, draft.Name, Desired: desired);
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = JobKind.Registry, Registry = change, Destination = draft.Parent,
                    Description = RegistryChangeRunner.Describe(change),
                });
                CloseRegistryNewValue();
                _status = RegistryMsg.IdNewRegistryValueAcceptedF12Text(job.ShortId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { _registryNewProblem = RegistryMsg.ValueNotAdmittedText(ErrorText.ForPeople(ex)); }
        }
    }

    private void CloseRegistryNewValue()
    {
        _registryNewValue = null;
        _registryNewDesired = null;
        _registryNewDigest = null;
        _registryNewProblem = null;
        ClosePage(page => page is Page.RegistryNewValueName or Page.RegistryNewValueData or Page.RegistryNewValueReview);
        _field.Set("");
    }

    private void DrawRegistryNewValueName(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft) return;
        frame.PutTitle(RegistryMsg.NewValueNameTitleText);
        PutRegistryView(frame, draft.Parent);
        PutPathEnd(frame, 2, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        frame.Put(4, 0, FitKeys(_width, RegistryMsg.OneAbsentHkcuValueEmptyName()), tone: FrameTone.Muted);
        PutField(frame, 6, RegistryMsg.ValueNameFieldText);
        frame.Put(8, 0, Fmt.Gap(RegistryMsg.NameLabelText, TerminalEvidence.Name(RegistryValueName(FieldText))), limit: _width, tone: FrameTone.Target);
        frame.Put(_height - 3, 0, _registryNewProblem ??
            (RegistryNewValueCurrent(draft) ? RegistryMsg.EnterChecksThatThisValueAbsentText() :
                RegistryMsg.ListingChangedCancelReadParentAgainText), limit: _width,
            tone: _registryNewProblem is null && RegistryNewValueCurrent(draft) ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, RegistryMsg.EnterNextDataTypeEscCancelText(), tone: FrameTone.Accent);
    }

    private void DrawRegistryNewValueData(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft) return;
        uint type = RegistryNewTypes[_registryNewTypeIndex];
        frame.PutTitle(RegistryMsg.NewValueDataTitleText);
        PutPathEnd(frame, 1, RegistryMsg.ParentLabelText, TerminalText.PathEvidence(draft.Parent.Path), FrameTone.Target);
        PutPathEnd(frame, 2, RegistryMsg.NameLabelText, TerminalText.NameEvidence(RegistryValueName(draft.Name)), FrameTone.Target);
        frame.Put(4, 0, TerminalText.InRow(3, Fmt.Gap(RegistryMsg.TypeLabelText, TerminalText.Code(RegistryValueCodec.TypeName(type))),
            RegistryMsg.TypeCyclesText()), tone: FrameTone.Target);
        frame.Put(5, 0, type == 1 ? RegistryMsg.TextInputText : type == 4 ? RegistryMsg.NumberInputText : RegistryMsg.HexInputText, tone: FrameTone.Muted);
        PutField(frame, 7, type == 3 ? RegistryMsg.HexBytesFieldText : type == 4 ? RegistryMsg.NumberFieldText : RegistryMsg.TextFieldText);
        frame.Put(9, 0, FitKeys(_width, RegistryMsg.OneLineAtMostLimitCharacters(1_024)),
            tone: FrameTone.Muted);
        frame.Put(_height - 3, 0, _registryNewProblem ?? RegistryMsg.EnterEncodesExactBytesSeparateApprovalText(), limit: _width,
            tone: _registryNewProblem is null ? FrameTone.Muted : FrameTone.Warning);
        frame.Put(_height - 1, 0, RegistryMsg.TabTypeEnterReviewBytesEscText(), tone: FrameTone.Accent);
    }

    private void DrawRegistryNewValueReview(TerminalFrame frame)
    {
        if (_registryNewValue is not { } draft || _registryNewDesired is not { } desired) return;
        frame.PutTitle(RegistryMsg.ReviewNewValueTitleText);
        PutRegistryView(frame, draft.Parent);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        var details = new List<(LocalizedText Text, FrameTone Tone)>
        {
            (Fmt.Gap(RegistryMsg.ParentKeyLabelText, TerminalEvidence.Path(draft.Parent.Path)), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.ValueNameLabelText, TerminalEvidence.Name(RegistryValueName(draft.Name))), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.TargetValueLabelText, TerminalEvidence.Path(draft.Parent.Path, '\\', RegistryValueName(draft.Name))), FrameTone.Target),
            (Fmt.Gap(RegistryMsg.TypeLabelText, TerminalText.Code(RegistryValueCodec.TypeName(desired.Type))), FrameTone.Default),
            (RegistryExactBytes(desired.Data.Length, _registryNewDigest), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.DataLabelText, TerminalEvidence.OutsideText(FieldText)), FrameTone.Default),
            EmptyRow,
            (Fmt.Gap(RegistryMsg.ScopeLabelText, RegistryMsg.NewValueScopeText), FrameTone.Default),
            (Fmt.Gap(RegistryMsg.ConflictLabelText, RegistryMsg.NewValueConflictText), FrameTone.Warning),
            (Fmt.Gap(RegistryMsg.OutcomeLabelText, RegistryMsg.NewValueOutcomeText), FrameTone.Muted),
        };
        if (TerminalText.NeedsScalarEvidence(draft.Name))
            details.Insert(2, (Fmt.Gap(RegistryMsg.NameScalarsLabelText, TerminalEvidence.Escaped(TerminalText.ScalarEvidence(draft.Name))), FrameTone.Muted));
        DrawDetails(frame, details, 3, _height - 3);
        if (_registryNewProblem is { } problem)
            frame.Put(_height - 3, 0, problem, limit: _width, tone: FrameTone.Warning);
        else if (!RegistryNewValueCurrent(draft))
            frame.Put(_height - 3, 0, RegistryMsg.ListingChangedCancelReviewAgainText, tone: FrameTone.Warning);
        else frame.Put(_height - 3, 0, RegistryMsg.YSubmitsExactlyTheseBytesJobText(), tone: FrameTone.Success);
        frame.Put(_height - 2, 0, RegistryMsg.UpDownPgUpPgDnScrollApprovalText(), tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, RegistryMsg.YCreateValueEscEditDataText(), tone: FrameTone.Accent);
    }
}
