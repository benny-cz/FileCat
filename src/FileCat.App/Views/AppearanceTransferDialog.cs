using System.Runtime.Versioning;
using System.Security.Principal;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FileCat.App.Controls;
using FileCat.App.Messages;
using FileCat.App.Services;
using FileCat.App.ViewModels;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.App.Views;

[SupportedOSPlatform("windows")]
internal static class AppearanceTransferDialog
{
    private static readonly DialogBehavior Modal = new() { DismissOnBackdrop = false };

    internal static async Task<bool> ShowAsync(MainViewModel vm, bool hasDraftChanges)
    {
        bool elevated = WindowsTokenAuthority.IsHighIntegrity;
        var services = vm.Services;
        using var identity = WindowsIdentity.GetCurrent();
        var paths = services.Paths;
        var context = new SelectableTextBlock
        {
            Text = Fmt.Lines(SettingsMsg.TransferAccountText(identity.Name), ProfileLines(paths)),
            TextWrapping = TextWrapping.Wrap,
        };
        var status = Note("");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var copied = new TextBox { IsReadOnly = true, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        var primary = new Button
        {
            Content = elevated ? SettingsMsg.UseCopiedAppearance : SettingsMsg.CopyAppearanceForAdministrator,
        };
        var reverse = new Button
        {
            Content = elevated ? SettingsMsg.CopySessionAppearance : SettingsMsg.ReviewAdministratorAppearance,
        };
        var workspace = new Button
        {
            Content = elevated ? SettingsMsg.UseCopiedWorkspace : SettingsMsg.CopyWorkspaceForAdministrator,
        };
        var combined = new Button { Content = elevated ? SettingsMsg.UseCopiedBoth : SettingsMsg.CopyBothForAdministrator };
        var reverseActions = new StackPanel { Spacing = 6, Children = { reverse } };
        var rememberedActions = new StackPanel { Spacing = 6 };
        var closer = new DialogCloser();
        var store = services.AdministratorTransfers;

        CheckBox? RememberChoice(bool selectedByDefault = false) => store is null ? null : new CheckBox
        {
            Content = SettingsMsg.RememberTransfer,
            IsChecked = selectedByDefault,
        };

        void ClearCopy()
        {
            copied.Text = null;
            copied.IsVisible = false;
        }

        void ShowCopy(string text, AppearanceTransferKind kind, LocalizedText nextAction)
        {
            AutomationProperties.SetName(copied, SettingsMsg.TransferTextName(kind));
            copied.Text = text;
            copied.IsVisible = true;
            status.Text = WindowsClipboardFileDrop.WriteText(vm.NativeOwner(), text)
                ? SettingsMsg.TransferCopied(kind, nextAction)
                : SettingsMsg.TransferNotCopied(kind, nextAction);
        }

        void Copy()
        {
            ClearCopy();
            try
            {
                var source = elevated ? services.Settings : services.NormalAppearanceSettings.ReadSaved();
                ShowCopy(AppearanceTransferV2.Export(source), AppearanceTransferKind.Appearance,
                    elevated ? SettingsMsg.ReviewAdministratorAppearanceText : SettingsMsg.UseCopiedAppearanceText);
            }
            catch (FileNotFoundException) { status.Text = SettingsMsg.NoSavedSettings; }
            catch (Exception ex) when (IsSettingsError(ex)) { status.Text = ErrorText.ForPeople(ex); }
        }

        async Task ReviewWorkspaceAsync(WorkspaceTransfer transfer, AppearanceTransfer? appearance = null)
        {
            List<LocalizedText> changes = [.. appearance?.DescribeChanges(services.Settings) ?? []];
            for (int i = 0; i < transfer.Panels.Length; i++)
            {
                var panel = transfer.Panels[i];
                changes.Add(Fmt.Parts(SettingsMsg.PanelNumberText(i + 1), panel.Folders.Length == 0 ? SettingsMsg.HomePlaceText : null));
                changes.AddRange(panel.Folders.Select(folder => DialogText.WholePath(folder)));
            }
            if (transfer.ColumnProfiles is { } profiles)
            {
                var set = new ColumnProfileSet(profiles);
                changes.Add(SettingsMsg.CopiedColumnProfilesText(Fmt.List(Enumerable.Range(0, set.Count).Select(set.NameOf), ListKind.Plain)));
                if (ColumnProfileSet.ForElevatedSession(profiles).Withheld is { Length: > 0 } withheld)
                    changes.Add(SettingsMsg.ColumnsNotShownHereText(Fmt.List(withheld, ListKind.Plain)));
            }
            var kind = appearance is null ? AppearanceTransferKind.Workspace : AppearanceTransferKind.AppearanceAndWorkspace;
            var description = Fmt.Sentences(SettingsMsg.TransferEffectText(kind),
                transfer.ColumnProfiles is null ? null : SettingsMsg.TransferBringsProfilesText,
                SettingsMsg.TransferOpensLocalFoldersText,
                paths.DataRoot is null ? null : SettingsMsg.TransferForSessionOnlyText);
            var remember = RememberChoice(selectedByDefault: appearance is not null);
            string apply = appearance is null ? SettingsMsg.ApplyWorkspaceForSession : SettingsMsg.ApplyForSession;
            if (await ConfirmChangesAsync(vm, SettingsMsg.UseInAdministratorSession(kind), description, changes, apply, remember) &&
                await vm.UseTransferredWorkspaceAsync(transfer, remember?.IsChecked == true, appearance))
                closer.Close(true);
        }

        if (elevated)
        {
            primary.Click += async (_, _) =>
            {
                var value = await ReadAppearanceAsync(vm, SettingsMsg.UseCopiedTitle(AppearanceTransferKind.Appearance));
                if (value is null) return;
                var changes = value.DescribeChanges(services.Settings);
                var remember = RememberChoice();
                if (await ConfirmChangesAsync(vm, SettingsMsg.UseInAdministratorSession(AppearanceTransferKind.Appearance),
                    SettingsMsg.TransferEffectText(AppearanceTransferKind.Appearance),
                    changes, SettingsMsg.ApplyForSession, remember))
                {
                    value.ApplyTo(services.Settings);
                    vm.RefreshAppearance();
                    var message = SettingsMsg.AppearanceAppliedText;
                    bool saveFailed = false;
                    if (remember?.IsChecked == true && store is not null)
                    {
                        try
                        {
                            store.RememberAppearance(value);
                            message = SettingsMsg.AppearanceAppliedRememberedText;
                        }
                        catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                        {
                            saveFailed = true;
                            message = Fmt.Sentences(message, SettingsMsg.CouldNotRememberAppearanceText(ErrorText.ForPeople(ex)));
                        }
                    }
                    vm.Notify(message, saveFailed);
                    closer.Close(true);
                }
            };
            workspace.Click += async (_, _) =>
            {
                var value = await ReadTransferAsync(vm, SettingsMsg.UseCopiedTitle(AppearanceTransferKind.Workspace), AppearanceTransferKind.Workspace,
                    WorkspaceTransfer.MaxCharacters, WorkspaceTransfer.Decode, SettingsMsg.CopyWorkspaceForAdministratorText);
                if (value is not null) await ReviewWorkspaceAsync(value);
            };
            combined.Click += async (_, _) =>
            {
                var value = await ReadTransferAsync(vm, SettingsMsg.UseCopiedTitle(AppearanceTransferKind.AppearanceAndWorkspace), AppearanceTransferKind.AppearanceAndWorkspace,
                    CombinedTransfer.MaxCharacters, CombinedTransfer.Decode, SettingsMsg.CopyBothForAdministratorText);
                if (value is not null) await ReviewWorkspaceAsync(value.Workspace, value.Appearance);
            };
            if (store is not null)
            {
                var forget = new Button { Content = SettingsMsg.ForgetTransfers };
                forget.Click += async (_, _) =>
                {
                    if (!await vm.Dialogs.ConfirmAsync(SettingsMsg.ForgetTransfersTitle, SettingsMsg.ForgetTransfersQuestion,
                        SettingsMsg.ConfirmForgetTransfers, danger: true)) return;
                    try
                    {
                        store.Forget();
                        status.Text = SettingsMsg.TransfersForgotten;
                    }
                    catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                    {
                        status.Text = SettingsMsg.CouldNotForgetTransfers(ErrorText.ForPeople(ex));
                    }
                };
                rememberedActions.Children.Add(forget);
            }
            else if (paths.DataRoot is not null)
                rememberedActions.Children.Add(Note(SettingsMsg.DataLaunchesRememberNothing));
            reverse.Click += (_, _) => Copy();
        }
        else
        {
            primary.Click += (_, _) => Copy();
            combined.Click += (_, _) =>
            {
                ClearCopy();
                try
                {
                    var appearance = AppearanceTransferV2.Capture(services.NormalAppearanceSettings.ReadSaved());
                    var transfer = new CombinedTransfer(appearance, WorkspaceTransfer.Capture(vm.Workspace, services.Columns));
                    ShowCopy(transfer.Encode(), AppearanceTransferKind.AppearanceAndWorkspace, SettingsMsg.UseCopiedBothText);
                }
                catch (FileNotFoundException)
                {
                    status.Text = SettingsMsg.NoSavedAppearance;
                }
                catch (Exception ex) when (IsSettingsError(ex))
                {
                    status.Text = SettingsMsg.CouldNotCopyBoth(ErrorText.ForPeople(ex));
                }
            };
            workspace.Click += (_, _) =>
            {
                ClearCopy();
                try
                {
                    ShowCopy(WorkspaceTransfer.Capture(vm.Workspace, services.Columns).Encode(), AppearanceTransferKind.Workspace, SettingsMsg.UseCopiedWorkspaceText);
                }
                catch (Exception ex) when (IsSettingsError(ex)) { status.Text = SettingsMsg.CouldNotCopyWorkspace(ErrorText.ForPeople(ex)); }
            };
            var undo = new Button { Content = SettingsMsg.UndoAppearanceReplacement };
            reverseActions.Children.Add(undo);
            reverse.Click += async (_, _) => await ReviewNormalAsync(undo: false);
            undo.Click += async (_, _) => await ReviewNormalAsync(undo: true);
            reverse.IsEnabled = undo.IsEnabled = !services.SettingsReadOnly;
        }

        async Task ReviewNormalAsync(bool undo)
        {
            if (hasDraftChanges)
            {
                status.Text = SettingsMsg.SaveDraftFirst;
                return;
            }
            try
            {
                var value = undo ? null : await ReadAppearanceAsync(vm, SettingsMsg.ReviewAdministratorAppearanceTitle, copyBack: true);
                if (!undo && value is null) return;
                var saved = services.NormalAppearanceSettings;
                var review = undo ? saved.ReviewUndo() : saved.ReviewReplacement(value!);
                if (review.Changes.Count == 0)
                {
                    status.Text = SettingsMsg.AppearanceAlreadyMatches;
                    return;
                }
                if (!await ConfirmChangesAsync(vm, undo ? SettingsMsg.UndoAppearanceReplacementTitle : SettingsMsg.ReplaceNormalAppearanceTitle,
                    ProfileLines(paths), review.Changes,
                    undo ? SettingsMsg.RestorePreviousAppearance : SettingsMsg.ReplaceAppearanceSettings)) return;
                string backup = services.TryReplaceNormalAppearance(review);
                vm.RefreshAppearance();
                await vm.Dialogs.ShowCustomAsync(SettingsMsg.NormalAppearanceSaved, new SelectableTextBlock
                {
                    Text = SettingsMsg.PreviousSettingsSaved(PathValue.Local(backup)),
                    TextWrapping = TextWrapping.Wrap,
                }, [new DialogButton(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true)], behavior: Modal);
                closer.Close(true);
            }
            catch (Exception ex) when (IsSettingsError(ex)) { status.Text = ErrorText.ForPeople(ex); }
        }

        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                context, combined, primary, workspace, rememberedActions,
                new Expander { Header = SettingsMsg.CopyBack, Content = reverseActions }, status, copied,
            },
        };
        return await vm.Dialogs.ShowCustomAsync(SettingsMsg.CopyBetweenSessionsTitle, body,
            [new DialogButton(DialogContractsMsg.Close, false, IsDefault: true, IsCancel: true)],
            initialFocus: combined, closer: closer, behavior: Modal) is true;
    }

    /// <summary>The profile whose settings change, and its file.</summary>
    private static LocalizedText ProfileLines(AppPaths paths) =>
        Fmt.Lines(SettingsMsg.TransferProfileText(paths.ProfileName), DialogText.WholePath(paths.SettingsFile));

    private static Task<AppearanceTransfer?> ReadAppearanceAsync(MainViewModel vm, [DisplayText] string title, bool copyBack = false) =>
        ReadTransferAsync(vm, title, AppearanceTransferKind.Appearance, AppearanceTransfer.MaxCharacters,
            text => AppearanceTransfer.TryParse(text, ThemeManager.Names, out var value) ? value : null,
            copyBack ? SettingsMsg.CopySessionAppearanceText : SettingsMsg.CopyAppearanceForAdministratorText, copyBack);

    /// <summary>What a pasted text holds when that is something else than <paramref name="wanted"/>; null when it can be the wanted text.</summary>
    internal static AppearanceTransferKind? OtherKind(AppearanceTransferKind wanted, string? text)
    {
        if (wanted != AppearanceTransferKind.Appearance && AppearanceTransferV1.HasHeader(text)) return AppearanceTransferKind.Appearance;
        if (wanted != AppearanceTransferKind.Workspace && WorkspaceTransfer.HasHeader(text)) return AppearanceTransferKind.Workspace;
        if (wanted != AppearanceTransferKind.AppearanceAndWorkspace && CombinedTransfer.HasHeader(text)) return AppearanceTransferKind.AppearanceAndWorkspace;
        return null;
    }

    private static async Task<T?> ReadTransferAsync<T>(MainViewModel vm, [DisplayText] string title, AppearanceTransferKind kind, int limit,
        Func<string?, T?> decode, LocalizedText copyAction, bool fromAdministrator = false) where T : class
    {
        var input = new TextBox { MaxLength = limit, PlaceholderText = SettingsMsg.PasteTransferHint(kind) };
        AutomationProperties.SetName(input, SettingsMsg.PastedTransferName(kind));
        var copyHelp = fromAdministrator ? SettingsMsg.CopyInAdministratorWindowText(copyAction) : SettingsMsg.CopyInNormalWindowText(copyAction);
        var status = Note(copyHelp);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        var paste = new Button { Content = SettingsMsg.PasteTransfer(kind) };
        // A text with both parts belongs into the dialog of its own, unless it comes from an administrator window.
        LocalizedText? Mismatch(string? text) => OtherKind(kind, text) is not { } other ? null
            : Fmt.Sentences(SettingsMsg.OtherTransferPastedText(other), other == AppearanceTransferKind.AppearanceAndWorkspace && !fromAdministrator
                ? SettingsMsg.ChooseInTransferDialogText(SettingsMsg.UseCopiedBothText) : copyHelp);

        void Paste()
        {
            // Read up to the largest format's limit so each dialog can identify a mismatched transfer.
            string? text = WindowsClipboardFileDrop.ReadBoundedText(CombinedTransfer.MaxCharacters);
            if (text is null)
            {
                status.Text = Fmt.Sentences(SettingsMsg.NothingToPasteText, copyHelp);
                return;
            }
            var error = Mismatch(text);
            if (error is null && text.Length > limit) error = Fmt.Sentences(SettingsMsg.TransferTooLongText(kind), copyHelp);
            if (error is not null)
            {
                input.Text = null;
                status.Text = error;
                return;
            }
            input.Text = text;
            status.Text = copyHelp;
        }
        paste.Click += (_, _) => Paste();
        input.PastingFromClipboard += (_, e) =>
        {
            e.Handled = true;
            Paste();
        };
        T? value = null;
        bool Validate()
        {
            value = decode(input.Text);
            if (value is not null) return true;
            status.Text = Mismatch(input.Text) ?? Fmt.Sentences(SettingsMsg.TransferUnreadableText(kind), copyHelp);
            input.Focus();
            return false;
        }
        var body = new StackPanel { Spacing = 8, Children = { input, paste, status } };
        var result = await vm.Dialogs.ShowCustomAsync(title, body,
            [new DialogButton(DialogContractsMsg.Cancel, false, IsCancel: true), new DialogButton(SettingsMsg.ReviewTransfer, true, IsDefault: true) { Validate = Validate }],
            initialFocus: input, behavior: Modal);
        return result is true ? value : null;
    }

    private static async Task<bool> ConfirmChangesAsync(MainViewModel vm, [DisplayText] string title, LocalizedText description,
        IReadOnlyList<LocalizedText> changes, [DisplayText] string confirm, CheckBox? remember = null)
    {
        var body = new StackPanel { Spacing = 8, Children = { Note(description) } };
        var apply = new DialogButton(confirm, true);
        if (remember is not null)
        {
            body.Children.Add(remember);
            DialogButtonSnapshot ApplyLabel() => new(remember.IsChecked == true ? SettingsMsg.ApplyAndRemember : confirm);
            var presentation = new DialogButtonPresentation(ApplyLabel());
            remember.IsCheckedChanged += (_, _) => presentation.Update(ApplyLabel());
            apply = apply with { Presentation = presentation };
        }
        foreach (var change in changes) body.Children.Add(Note(change));
        return await vm.Dialogs.ShowCustomAsync(title, body,
            [new DialogButton(SettingsMsg.KeepMySettings, false, IsDefault: true, IsCancel: true), apply],
            behavior: Modal) is true;
    }

    private static TextBlock Note([DisplayText] string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static bool IsSettingsError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;
}
