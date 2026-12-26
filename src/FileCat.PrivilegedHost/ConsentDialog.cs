using System.Runtime.InteropServices;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.PrivilegedHost.Messages;

namespace FileCat.PrivilegedHost;

/// <summary>What one window of the helper shows, before it becomes the structure of Windows.</summary>
internal sealed record ConsentWindow(uint Flags, string Title, string Instruction, string Content)
{
    public nint Icon { get; init; }
    public uint CommonButtons { get; init; }
    public int DefaultButton { get; init; }
    /// <summary>The buttons beside the common ones, in their order.</summary>
    public IReadOnlyList<(int Id, string Text)> Buttons { get; init; } = [];
    /// <summary>The pages of steps; empty in a window that asks nothing.</summary>
    public IReadOnlyList<string> Pages { get; init; } = [];
    public string? HidePages { get; init; }
    public string? ShowPages { get; init; }
    public string? Footer { get; init; }
}

/// <summary>The two windows of Windows through which the helper speaks. Only a test gives it others.</summary>
internal interface IConsentWindows
{
    /// <summary>The button that closed the window, or null when this Windows could not show it.</summary>
    int? TaskDialog(ConsentWindow window, Func<bool>? isCurrent);
    int MessageBox(string text, string caption, uint type);
}

/// <summary>
/// The consent window (ADR-14). UAC identifies only this program, so the broker itself shows exactly which steps it
/// will run; Cancel is the default, so a reflexive Enter never approves a plan.
/// </summary>
internal static partial class ConsentDialog
{
    internal const int RunButton = 100, EarlierButton = 101, LaterButton = 102;
    private const int IdCancel = 2, IdOk = 1, IdYes = 6;
    [Technical]
    private const string ProgramName = "FileCat";
    private const uint AllowCancellation = 0x0008, ExpandedByDefault = 0x0080, CallbackTimer = 0x0800, SizeToContent = 0x01000000;
    /// <summary>TDF_RTL_LAYOUT; MB_RTLREADING and MB_RIGHT.</summary>
    internal const uint RightToLeftLayout = 0x2000, RightToLeftReading = 0x100000, RightAligned = 0x80000;
    private const uint TdnCreated = 0, TdnButtonClicked = 2, TdnTimer = 4;
    private const uint TdmClickButton = 0x0400 + 102, TdmSetElementText = 0x0400 + 108, TdmEnableButton = 0x0400 + 111;
    // TASKDIALOG_ELEMENTS: TDE_CONTENT 0, TDE_EXPANDED_INFORMATION 1, TDE_FOOTER 2, TDE_MAIN_INSTRUCTION 3.
    private const nint TdeExpandedInformation = 1;

    // The pages of steps the open consent window moves through (one window at a time in this process).
    private static nint[] _pages = [];
    private static int _page;
    private const uint CancelButtonFlag = 0x0008, OkButtonFlag = 0x0001;
    private static readonly nint ShieldIcon = unchecked((ushort)-4), ErrorIcon = unchecked((ushort)-2);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogButton
    {
        public int Id;
        public nint Text;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogConfig
    {
        public uint Size;
        public nint Parent, Instance;
        public uint Flags, CommonButtons;
        public nint WindowTitle, MainIcon, MainInstruction, Content;
        public uint ButtonCount;
        public nint Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public nint RadioButtons;
        public int DefaultRadioButton;
        public nint VerificationText, ExpandedInformation, ExpandedControlText, CollapsedControlText, FooterIcon, Footer, Callback, CallbackData;
        public uint Width;
    }

    /// <summary>
    /// The words above the question. A plan of one of the three kinds whose title is a fixed token has the helper's own, chosen
    /// by its step and never by the title. Every other plan shows the title that came with it: untrusted text, kept on one
    /// visible line.
    /// </summary>
    internal static string Headline(ElevationPlan plan) => OwnHeadline(plan.Steps[0].Verb) ?? ElevationConsent.DisplayText(plan.Title);

    private static string? OwnHeadline(ElevatedVerb verb) => verb switch
    {
        ElevatedVerb.InspectFileSecurity => ConsentMsg.FileSecurityInspectHeadline,
        ElevatedVerb.ChangeFileSecurity => ConsentMsg.FileSecurityChangeHeadline,
        ElevatedVerb.EnumerateNtfsMetadata => ConsentMsg.MetadataHeadline,
        _ => null,
    };

    /// <summary>
    /// True only when the user chose "Run as administrator". <paramref name="pages"/> hold every step the plan runs; a
    /// plan of several pages gets Earlier and Later buttons, so no step is ever left out of view (release issue I17).
    /// The texts are shown as they are: what a plan or the system put into them was escaped where it was put in.
    /// </summary>
    public static bool Ask(string instruction, string content, IReadOnlyList<string> pages, string footer)
        => Ask(instruction, content, pages, footer, Native.Windows);

    internal static bool Ask(string instruction, string content, IReadOnlyList<string> pages, string footer, IConsentWindows windows)
        => AskCore(instruction, content, pages, footer, consentIsCurrent: null, ConsentMsg.OperationWindow, ConsentMsg.RunAsAdministrator, windows);

    internal static bool AskFileSecurity(ElevatedVerb verb, string content, IReadOnlyList<string> pages, string footer, Func<bool> isCurrent)
        => AskFileSecurity(verb, content, pages, footer, isCurrent, Native.Windows);

    internal static bool AskFileSecurity(ElevatedVerb verb, string content, IReadOnlyList<string> pages, string footer, Func<bool> isCurrent,
        IConsentWindows windows)
    {
        bool change = verb == ElevatedVerb.ChangeFileSecurity;
        return AskCore(OwnHeadline(change ? verb : ElevatedVerb.InspectFileSecurity)!, content, pages, footer, isCurrent,
            change ? ConsentMsg.SecurityChangeWindow : ConsentMsg.SecurityInspectionWindow,
            change ? ConsentMsg.ApplySecurityChange : ConsentMsg.InspectSecurity, windows);
    }

    internal static bool AskMetadata(string instruction, string content, IReadOnlyList<string> pages, string footer,
        Func<bool> isCurrent, Func<bool> stopRequested)
        => AskMetadata(instruction, content, pages, footer, isCurrent, stopRequested, Native.Windows);

    internal static bool AskMetadata(string instruction, string content, IReadOnlyList<string> pages, string footer,
        Func<bool> isCurrent, Func<bool> stopRequested, IConsentWindows windows)
    {
        // The stop marker lives on disk. Keep those opens off the dialog thread so an I/O delay cannot extend consent.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
        int stopped = 0;
        _ = Task.Run(async () =>
        {
            while (await poll.WaitForNextTickAsync().ConfigureAwait(false))
            {
                try { if (!stopRequested()) continue; }
                catch (ObjectDisposedException) { return; }
                Volatile.Write(ref stopped, 1);
                return;
            }
        });
        return AskCore(instruction, content, pages, footer, () => Volatile.Read(ref stopped) == 0 && isCurrent(),
            ConsentMsg.MetadataWindow, ConsentMsg.ReadMetadata, windows);
    }

    private static bool AskCore(string instruction, string content, IReadOnlyList<string> pages, string footer,
        Func<bool>? consentIsCurrent, string windowTitle, string runButton, IConsentWindows windows)
    {
        bool timed = consentIsCurrent is not null;
        var window = new ConsentWindow(AllowCancellation | ExpandedByDefault | SizeToContent | (timed ? CallbackTimer : 0) | LayoutFlag,
            windowTitle, instruction, content)
        {
            Icon = ShieldIcon,
            CommonButtons = CancelButtonFlag,
            DefaultButton = IdCancel,
            Buttons = pages.Count > 1
                ? [(EarlierButton, ConsentMsg.EarlierSteps), (LaterButton, ConsentMsg.LaterSteps), (RunButton, ConsentMsg.RunAsAdministrator)]
                : [(RunButton, runButton)],
            Pages = pages,
            HidePages = ConsentMsg.HideSteps,
            ShowPages = ConsentMsg.ShowSteps,
            Footer = footer,
        };
        if (windows.TaskDialog(window, consentIsCurrent) is not { } pressed)
            return !timed && FallbackAsk(instruction, content, pages, footer, windows);
        return pressed == RunButton && (consentIsCurrent?.Invoke() ?? true);
    }

    private static uint LayoutFlag => Loc.IsRightToLeft ? RightToLeftLayout : 0;
    private static uint ReadingFlags => Loc.IsRightToLeft ? RightToLeftReading | RightAligned : 0;

    /// <summary>Reports why nothing was run (the user just approved UAC and deserves an answer).</summary>
    public static void Refuse(LocalizedText reason) => Refuse(reason, Native.Windows);

    internal static void Refuse(LocalizedText reason, IConsentWindows windows)
    {
        const uint Error = 0x10;
        var window = new ConsentWindow(AllowCancellation | SizeToContent | LayoutFlag, ConsentMsg.OperationWindow, ConsentMsg.NothingRunHeadline,
            reason.ToString())
        {
            Icon = ErrorIcon, CommonButtons = OkButtonFlag, DefaultButton = IdOk,
        };
        if (windows.TaskDialog(window, isCurrent: null) is null)
            windows.MessageBox(ConsentMsg.NothingRun(reason), ProgramName, Error | ReadingFlags);
    }

    /// <summary>
    /// Without the task dialog a message box asks; it cannot move through pages, so a plan that does not fit on one is
    /// refused rather than approved unseen.
    /// </summary>
    private static bool FallbackAsk([DisplayText] string instruction, [DisplayText] string content, [DisplayText] IReadOnlyList<string> pages, [DisplayText] string footer, IConsentWindows windows)
    {
        const uint Error = 0x10, YesNo = 0x4, Warning = 0x30, SecondDefault = 0x100, TopMost = 0x40000;
        LocalizedText asked = LocalizedText.Rendered(instruction), covered = LocalizedText.Rendered(content);
        if (pages.Count > 1)
        {
            windows.MessageBox(ConsentMsg.StepsDoNotFit(asked, covered), ConsentMsg.OperationWindow, Error | ReadingFlags);
            return false;
        }
        return windows.MessageBox(ConsentMsg.RunStepsQuestion(asked, covered, LocalizedText.Rendered(pages[0]), LocalizedText.Rendered(footer)),
            ConsentMsg.OperationWindow, YesNo | Warning | SecondDefault | TopMost | ReadingFlags) == IdYes;
    }

    /// <summary>The windows of Windows itself.</summary>
    private sealed class Native : IConsentWindows
    {
        internal static readonly Native Windows = new();

        public unsafe int? TaskDialog(ConsentWindow window, Func<bool>? isCurrent)
        {
            var strings = new List<nint>();
            GCHandle lifetime = default;
            nint S(string s)
            {
                var p = Marshal.StringToHGlobalUni(s);
                strings.Add(p);
                return p;
            }
            try
            {
                _pages = window.Pages.Select(S).ToArray();
                _page = 0;
                if (isCurrent is not null) lifetime = GCHandle.Alloc(isCurrent);
                TaskDialogButton[] buttons = [.. window.Buttons.Select(b => new TaskDialogButton { Id = b.Id, Text = S(b.Text) })];
                fixed (TaskDialogButton* first = buttons)
                {
                    var config = new TaskDialogConfig
                    {
                        Size = (uint)sizeof(TaskDialogConfig),
                        Flags = window.Flags,
                        CommonButtons = window.CommonButtons,
                        WindowTitle = S(window.Title),
                        MainIcon = window.Icon,
                        MainInstruction = S(window.Instruction),
                        Content = S(window.Content),
                        ButtonCount = (uint)buttons.Length,
                        Buttons = (nint)first,
                        DefaultButton = window.DefaultButton,
                        ExpandedInformation = _pages.Length > 0 ? _pages[0] : 0,
                        ExpandedControlText = window.HidePages is { } hide ? S(hide) : 0,
                        CollapsedControlText = window.ShowPages is { } show ? S(show) : 0,
                        Footer = window.Footer is { } footer ? S(footer) : 0,
                        Callback = _pages.Length > 1 || isCurrent is not null
                            ? (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint, int>)&OnNotify : 0,
                        CallbackData = lifetime.IsAllocated ? GCHandle.ToIntPtr(lifetime) : 0,
                    };
                    int pressed;
                    return TaskDialogIndirect(&config, &pressed, null, null) == 0 ? pressed : null;
                }
            }
            catch (EntryPointNotFoundException) { return null; }
            finally
            {
                if (lifetime.IsAllocated) lifetime.Free();
                _pages = [];
                foreach (var p in strings) Marshal.FreeHGlobal(p);
            }
        }

        public int MessageBox(string text, string caption, uint type) => ConsentDialog.MessageBox(0, text, caption, type);
    }

    /// <summary>Earlier and Later show another page of steps and keep the window open (S_FALSE).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int OnNotify(nint window, uint notification, nint wParam, nint lParam, nint data)
    {
        if (notification == TdnCreated)
        {
            if (_pages.Length > 1) ShowPage(window);
            return 0;
        }
        if (data != 0 && (notification == TdnTimer || (notification == TdnButtonClicked && (int)wParam == RunButton)))
        {
            var isCurrent = (Func<bool>)GCHandle.FromIntPtr(data).Target!;
            if (isCurrent()) return 0;
            // Close only this task dialog. Cancel's notification does not evaluate the lifetime or send another message.
            if (notification == TdnTimer) SendMessage(window, TdmClickButton, IdCancel, 0);
            return notification == TdnButtonClicked ? 1 : 0;
        }
        if (notification != TdnButtonClicked || (int)wParam is not (EarlierButton or LaterButton)) return 0;
        _page = Math.Clamp(_page + ((int)wParam == LaterButton ? 1 : -1), 0, _pages.Length - 1);
        ShowPage(window);
        return 1;
    }

    private static void ShowPage(nint window)
    {
        SendMessage(window, TdmSetElementText, TdeExpandedInformation, _pages[_page]);
        SendMessage(window, TdmEnableButton, EarlierButton, _page > 0 ? 1 : 0);
        SendMessage(window, TdmEnableButton, LaterButton, _page < _pages.Length - 1 ? 1 : 0);
    }

    [LibraryImport("comctl32.dll")]
    private static unsafe partial int TaskDialogIndirect(TaskDialogConfig* config, int* button, int* radioButton, int* verificationChecked);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);
}
