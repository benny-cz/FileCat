using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.Views;
using FileCat.Core.Localization;

namespace FileCat.App.Tests;

/// <summary>Row T-62 of <c>CONVERSION_RULES.md</c> §5: whether a hex save runs is a property of its window, not a word of its status.</summary>
public sealed class UnsavedWindowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task Discard_is_refused_while_a_hex_save_runs_under_a_pseudo_language()
    {
        var (services, vm, main, root) = AccessibilityTests.OpenMainWindow();
        string file = Path.Combine(root, "saving.bin");
        byte[] original = [1, 2, 3, 4];
        File.WriteAllBytes(file, original);
        using var language = Loc.UseForTest("qps-ploc");
        try
        {
            Assert.Null(HexEditorWindow.OpenOrActivate(services, file));
            var hex = Assert.Single(HexEditorWindow.OpenWindows);
            Type(hex, "aB");
            Assert.True(hex.HasUnsavedWork);
            hex.SetSaving(true);

            Assert.False(await AnswerAsync(vm.ConfirmExitWithActiveWorkAsync(reviewAnalyses: false), main));
            Assert.Same(hex, Assert.Single(HexEditorWindow.OpenWindows));
            var refusal = vm.RecentNotifications[^1];
            Assert.True(refusal.IsError);

            // Once the save has ended, the same answer closes the window and leaves the file as it was.
            hex.SetSaving(false);
            Assert.True(await AnswerAsync(vm.ConfirmExitWithActiveWorkAsync(reviewAnalyses: false), main));
            Assert.Empty(HexEditorWindow.OpenWindows);
            Assert.Same(refusal, vm.RecentNotifications[^1]);
            Assert.Equal(original, File.ReadAllBytes(file));
        }
        finally
        {
            foreach (var window in HexEditorWindow.OpenWindows.ToArray()) window.CloseNow();
            AccessibilityTests.Close(services, main, root);
        }

        // "Discard edits and exit": the question's dangerous answer.
        static async Task<bool> AnswerAsync(Task<bool> closing, Window main)
        {
            Button? Discard() => main.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("danger") && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            for (int i = 0; i < 250 && Discard() is null; i++) await Task.Delay(20, Ct);
            Assert.NotNull(Discard());
            Discard()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return await closing.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
    }

    [AvaloniaFact]
    public async Task IsSaving_follows_the_save()
    {
        var (services, _, main, root) = AccessibilityTests.OpenMainWindow();
        string file = Path.Combine(root, "saved.bin");
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        HexEditorWindow? hex = null;
        var states = new List<bool>();
        void Note()
        {
            if (states.Count == 0 || states[^1] != hex!.IsSaving) states.Add(hex!.IsSaving);
        }
        try
        {
            Assert.Null(HexEditorWindow.OpenOrActivate(services, file));
            hex = Assert.Single(HexEditorWindow.OpenWindows);
            Type(hex, "aB");
            Assert.False(hex.IsSaving);
            HexEditorWindow.UnsavedStateChanged += Note;

            // Ctrl+S asks once, Enter confirms; the save itself runs in the background.
            hex.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, "s");
            Dispatcher.UIThread.RunJobs();
            Assert.False(hex.IsSaving);
            hex.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            for (int i = 0; i < 500 && (hex.HasUnsavedWork || !states.Contains(true)); i++) await Task.Delay(20, Ct);

            Assert.False(hex.HasUnsavedWork);
            Assert.False(hex.IsSaving);
            Assert.Equal([true, false], states);
            using var reading = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.Equal(0xAB, reading.ReadByte());
        }
        finally
        {
            HexEditorWindow.UnsavedStateChanged -= Note;
            foreach (var window in HexEditorWindow.OpenWindows.ToArray()) window.CloseNow();
            AccessibilityTests.Close(services, main, root);
        }
    }

    private static void Type(HexEditorWindow window, string digits)
    {
        window.GetVisualDescendants().OfType<HexView>().Single().Focus();
        foreach (char digit in digits) window.KeyTextInput(digit.ToString());
    }
}
