using System.Collections.Concurrent;
using System.Runtime.Versioning;
using FileCat.Core.Commands;
using Microsoft.Win32;

namespace FileCat.Terminal.Tests;

/// <summary>
/// C-01 on a Registry review that captures after it opens (core review round 2, #1): a submitting key that arrived while
/// it captured makes it ask first once it is ready.
/// </summary>
public sealed class TerminalRegistryAskFirstTests
{
    [Fact]
    public void A_Y_held_while_a_Registry_copy_review_captures_asks_first_once_it_is_ready()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("The Registry needs Windows."); return; }
        Run();
    }

    [SupportedOSPlatform("windows")]
    private static void Run()
    {
        string root = @"Software\FileCatTerminalTests\" + Guid.NewGuid().ToString("N");
        using (var source = Registry.CurrentUser.CreateSubKey(root + @"\src")) source.SetValue("v", "data");
        Registry.CurrentUser.CreateSubKey(root + @"\dst").Dispose();
        using var paths = new WindowsPermissionTerminalTests.WindowsTestPaths();
        var pending = new ConcurrentQueue<Action>();
        var owner = new OwnerDispatcher(action => pending.Enqueue(action));
        using var session = new LocalTerminalSession(paths, owner);
        long now = 1_000_000;
        session.Clock = () => now;
        string Frame()
        {
            while (pending.TryDequeue(out var callback)) callback();
            now += 1000;
            return session.Render(200, 24).AsMonospaceText();
        }
        bool Wait(Func<string, bool> condition) => SpinWait.SpinUntil(() => condition(Frame()), TimeSpan.FromSeconds(15));
        void Key(string name, KeyMods mods = KeyMods.None) => session.OnKey(new KeyChord(name, mods), null);
        void Open(string location)
        {
            Key("L", KeyMods.Ctrl);
            Key("U", KeyMods.Ctrl);
            session.OnPaste(location);
            Key("Enter");
        }
        try
        {
            Assert.True(Wait(frame => frame.Contains("ACTIVE", StringComparison.Ordinal)), Frame());
            // TARGET is the empty dst key, the ACTIVE panel the src key with its value v.
            Open(@"reg:HKCU\" + root + @"\dst");
            Assert.True(Wait(frame => frame.Contains("Opened ", StringComparison.Ordinal)), Frame());
            Key("Tab");
            Open(@"reg:HKCU\" + root + @"\src");
            Assert.True(Wait(frame => session.ActiveListingReady && frame.Contains("[1:src]", StringComparison.Ordinal)), Frame());
            Key("End");
            // F5 opens the review, which captures the value first; a held Y arrives meanwhile, before any frame takes the
            // capture's answer.
            Key("F5");
            session.OnKey(new KeyChord("Y", KeyMods.None), "y");
            Assert.True(Wait(frame => frame.Contains("Y Copy value to TARGET", StringComparison.Ordinal) &&
                !frame.Contains("Capturing the native type", StringComparison.Ordinal)), Frame());
            using (var target = Registry.CurrentUser.OpenSubKey(root + @"\dst")) Assert.Null(target!.GetValue("v"));
            // Ready, its Y asks first: the held key copied nothing.
            Key("Y");
            Assert.Equal("Copy it in the Registry? Enter copies it, Esc goes back.", session.OpenQuestionForTests);
            Frame();
            using (var target = Registry.CurrentUser.OpenSubKey(root + @"\dst")) Assert.Null(target!.GetValue("v"));
        }
        finally
        {
            owner.Stop();
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}
