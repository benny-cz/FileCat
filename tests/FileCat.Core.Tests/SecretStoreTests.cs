using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FileCat.Core.Localization;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class SecretStoreTests
{
    [Theory]
    // GNOME's "Choose password for new keyring" prompt cancelled on a desktop that signs in automatically (Ubuntu 26.04):
    // libsecret's error as FileCat received it, and the same in another language.
    [InlineData("g-dbus-error-quark", 19, "Object does not exist at path \u201c/org/freedesktop/secrets/collection/login\u201d", "there is no keyring to keep it in (creating one was cancelled or failed).")]
    [InlineData("g-dbus-error-quark", 41, "Objekt na cest\u011b \u201e/org/freedesktop/secrets/collection/login\u201c neexistuje", "there is no keyring to keep it in (creating one was cancelled or failed).")]
    // KDE's ksecretd when its "create a new wallet" dialog was cancelled (Fedora 45 KDE Plasma).
    [InlineData("g-dbus-error-quark", 41, "No such object path '/org/freedesktop/secrets/aliases/default'", "there is no keyring to keep it in (creating one was cancelled or failed).")]
    [InlineData("secret-error-quark", 3, "No such secret collection", "there is no keyring to keep it in (creating one was cancelled or failed).")]
    [InlineData("secret-error-quark", 2, "Cannot create an item in a locked collection", "the keyring stayed locked.")]
    [InlineData("g-io-error-quark", 19, "Operation was cancelled", "it was cancelled.")]
    // Anything else keeps the keyring's own words, including an UnknownMethod that is not about a collection.
    [InlineData("g-dbus-error-quark", 19, "No such method \u201cSearchItems\u201d", "No such method \u201cSearchItems\u201d")]
    [InlineData("g-dbus-error-quark", 2, "The name is not activatable", "The name is not activatable")]
    public void Keyring_errors_say_what_happened_instead_of_D_Bus_paths(string domain, int code, string message, string expected)
    {
        string text = KeyringErrors.Describe(SecretAction.Save, domain, code, message);
        Assert.Equal("The desktop keyring could not save the secret: " + expected, text);
        if (expected != message) Assert.DoesNotContain("/org/freedesktop", text);
    }

    /// <summary>Stands in for a keychain whose removals are slow (an unlock prompt, a busy keyring).</summary>
    private sealed class SlowStore : SerialSecretStore
    {
        private readonly ConcurrentDictionary<string, string> _values = new();
        public ConcurrentQueue<string> Calls { get; } = new();
        public ManualResetEventSlim DeleteStarted { get; } = new(false);
        public ManualResetEventSlim FinishDelete { get; } = new(false);
        public override bool IsPersistent => true;

        protected override string? ReadCore(string key)
        {
            Calls.Enqueue("read");
            return _values.GetValueOrDefault(key);
        }

        protected override void WriteCore(string key, string secret, string label)
        {
            Calls.Enqueue("write " + label);
            _values[key] = secret;
        }

        protected override void DeleteCore(string key)
        {
            DeleteStarted.Set();
            if (!FinishDelete.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("The test did not release the slow secret store.");
            Calls.Enqueue("delete");
            _values.TryRemove(key, out _);
        }
    }

    [Fact]
    public async Task Removal_returns_at_once_and_a_later_save_waits_for_it()
    {
        var store = new SlowStore();
        store.Write("k", "old", "Old label");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var caller = Task.Run(() => store.Delete("k"), ct);
            Assert.True(await Task.Run(() => store.DeleteStarted.Wait(TimeSpan.FromSeconds(10), ct), ct),
                "Delete did not reach the store.");
            await caller.WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        finally { store.FinishDelete.Set(); }
        store.Write("k", "new");
        Assert.Equal("new", store.Read("k"));
        Assert.Equal(["write Old label", "delete", "write FileCat: k", "read"], store.Calls);
    }

    [Fact]
    public void A_failing_removal_is_logged_and_later_calls_still_run()
    {
        var store = new FailingStore();
        store.Delete("k");
        Assert.Null(store.Read("k"));
    }

    private sealed class FailingStore : SerialSecretStore
    {
        public override bool IsPersistent => true;
        protected override string? ReadCore(string key) => null;
        protected override void WriteCore(string key, string secret, string label) => throw new IOException("locked");
        protected override void DeleteCore(string key) => throw new InvalidOperationException("native failure");
    }

    [Fact]
    public void A_native_failure_while_saving_is_an_IO_error()
    {
        Assert.Throws<IOException>(() => new FailingStore().Write("k", "secret"));
    }

    /// <summary>
    /// A Secret Service that never completes a cancelled unlock prompt: oo7 on Fedora 45 left FileCat's save waiting, and
    /// the SFTP connection that made it, on 18 December 2026.
    /// </summary>
    private sealed class UnansweringStore : SerialSecretStore
    {
        public ManualResetEventSlim Release { get; } = new(false);
        public override bool IsPersistent => true;
        protected override TimeSpan AnswerLimit => TimeSpan.FromSeconds(1);
        protected override SecretStoreKind Kind => SecretStoreKind.DesktopKeyring;
        protected override string? ReadCore(string key) => "kept";

        protected override void WriteCore(string key, string secret, string label)
        {
            if (!Release.Wait(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("The test did not release the unanswering store.");
        }

        protected override void DeleteCore(string key) { }
    }

    [Fact]
    public void A_call_the_store_never_answers_fails_in_time_and_later_calls_do_not_wait_for_it()
    {
        var store = new UnansweringStore();
        try
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<IOException>(() => store.Write("k", "secret"));
            Assert.Equal("The desktop keyring did not answer within 1 s.", error.Message);
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(20), $"The save waited {waited.Elapsed}.");
            // A later read runs at once instead of queueing behind the unanswered save.
            Assert.Equal("kept", store.Read("k"));
        }
        finally { store.Release.Set(); }
    }

    /// <summary>A keyring that is locked: a plain read would ask the person, and this one says so instead.</summary>
    private sealed class LockedStore : SerialSecretStore
    {
        public override bool IsPersistent => true;
        protected override string? ReadCore(string key) => throw new InvalidOperationException("The person was asked.");
        protected override string? ReadWithoutAskingCore(string key) => throw new SecretStoreLockedException(LocalizedText.Rendered("Locked."));
        protected override void WriteCore(string key, string secret, string label) { }
        protected override void DeleteCore(string key) { }
    }

    [Fact]
    public void Reading_without_asking_reports_a_locked_store_as_that()
    {
        Assert.Equal("Locked.", Assert.Throws<SecretStoreLockedException>(() => new LockedStore().ReadWithoutAsking("k")).Message);
        // A store that never asks reads the same either way.
        ISecretStore session = new SessionSecretStore();
        session.Write("k", "secret");
        Assert.Equal("secret", session.ReadWithoutAsking("k"));
    }

    private const string PrivateKeyring = "FILECAT_TEST_PRIVATE_KEYRING";

    /// <summary>
    /// GNOME Keyring itself, in a D-Bus session and a data folder of its own, with a stand-in for GNOME's prompt that notes
    /// it was asked and gives up, as a person's Cancel does.
    /// </summary>
    [Fact]
    public async Task A_locked_keyring_asks_nobody_on_a_quiet_read_and_is_named_after_a_cancelled_prompt()
    {
        if (Environment.GetEnvironmentVariable(PrivateKeyring) is { Length: > 0 } home)
        {
            CheckLockedKeyring(Path.Combine(home, "asked"));
            return;
        }
        if (!OperatingSystem.IsLinux()) { Assert.Skip("The desktop keyring is Linux's."); return; }
        if (!Installed("gnome-keyring-daemon") || !Installed("dbus-run-session"))
        {
            if (Environment.GetEnvironmentVariable("FILECAT_REQUIRE_SECRET_STORE") == "1") Assert.Fail("GNOME Keyring is not installed.");
            Assert.Skip("GNOME Keyring and dbus-run-session are not installed here.");
        }
        await RunAgain(root =>
        {
            string services = Directory.CreateDirectory(Path.Combine(root, "data", "dbus-1", "services")).FullName;
            string runtime = Directory.CreateDirectory(Path.Combine(root, "run"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
            string prompter = Path.Combine(root, "prompter");
            File.WriteAllText(prompter, $"#!/bin/sh\necho asked >> '{root}/asked'\nexit 1\n");
            File.SetUnixFileMode(prompter, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string name in new[] { "org.gnome.keyring.SystemPrompter", "org.gnome.keyring.PrivatePrompter" })
                File.WriteAllText(Path.Combine(services, name + ".service"), $"[D-BUS Service]\nName={name}\nExec={prompter}\n");
            var start = new ProcessStartInfo("dbus-run-session");
            start.ArgumentList.Add("--");
            start.ArgumentList.Add("/bin/sh");
            start.Environment["XDG_DATA_HOME"] = Path.Combine(root, "data");
            start.Environment["XDG_RUNTIME_DIR"] = runtime;
            foreach (string display in new[] { "DISPLAY", "WAYLAND_DISPLAY", "GNOME_KEYRING_CONTROL" }) start.Environment.Remove(display);
            return (start, "printf private | gnome-keyring-daemon --components=secrets --daemonize --unlock > /dev/null");
        });
    }

    /// <summary>
    /// A keychain of its own, locked. HOME moves the keychain list with it, so the person's own keychains are neither read
    /// nor changed. A plain read would bring up macOS's own prompt, so only the quiet one runs here.
    /// </summary>
    [Fact]
    public async Task A_locked_keychain_asks_nobody_on_a_quiet_read()
    {
        if (!OperatingSystem.IsMacOS()) { Assert.Skip("The keychain is macOS's."); return; }
        if (Environment.GetEnvironmentVariable(PrivateKeyring) is { Length: > 0 } home)
        {
            CheckLockedKeychain(home);
            return;
        }
        await RunAgain(root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "Library", "Preferences"));
            var start = new ProcessStartInfo("/bin/sh");
            start.Environment["HOME"] = root;
            return (start, "k=\"$HOME/private.keychain-db\" && security create-keychain -p private \"$k\" && " +
                "security default-keychain -s \"$k\" && security unlock-keychain -p private \"$k\"");
        });
    }

    /// <summary>
    /// Starts the calling test again as a program of its own, after a shell command that prepares a private store, and
    /// passes when it passes there.
    /// </summary>
    private static async Task RunAgain(Func<string, (ProcessStartInfo Shell, string Prepare)> privately,
        [System.Runtime.CompilerServices.CallerMemberName] string test = "")
    {
        string root = Directory.CreateTempSubdirectory("fc-keyring-").FullName; // for its user only, and short enough for a socket
        try
        {
            var (start, prepare) = privately(root);
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            start.Environment[PrivateKeyring] = root;
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(prepare + " && exec \"$@\"");
            start.ArgumentList.Add("sh");
            // The runner is this process's own program: the test host, or dotnet with the test assembly.
            start.ArgumentList.Add(Environment.ProcessPath!);
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(SecretStoreTests).Assembly.Location);
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add($"{typeof(SecretStoreTests).FullName}.{test}");
            using var session = Process.Start(start)!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var output = session.StandardOutput.ReadToEndAsync(limit.Token);
                var errors = session.StandardError.ReadToEndAsync(limit.Token);
                await session.WaitForExitAsync(limit.Token);
                string said = await output + await errors;
                Assert.True(session.ExitCode == 0 && said.Contains("Failed: 0", StringComparison.Ordinal), said);
            }
            finally { if (!session.HasExited) session.Kill(entireProcessTree: true); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static void CheckLockedKeychain(string home)
    {
        var store = SecretStores.ForThisOs();
        const string key = "FileCat/test/locked";
        MacKeychainStore.AllowPrompts(false);
        store.Write(key, "secret", "FileCat test item");
        Assert.Equal("secret", store.ReadWithoutAsking(key));
        using (var locking = Process.Start("security", ["lock-keychain", Path.Combine(home, "private.keychain-db")]))
        {
            locking.WaitForExit();
            Assert.Equal(0, locking.ExitCode);
        }
        MacKeychainStore.AllowPrompts(true); // as in the app
        var quiet = Assert.Throws<SecretStoreLockedException>(() => store.ReadWithoutAsking(key));
        Assert.Contains("keychain", quiet.Message);
        // The switch is the whole process's: a read the person asked for may bring up macOS's prompt again.
        Assert.True(MacKeychainStore.PromptsAllowed);
    }

    private static bool Installed(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(folder => folder.Length > 0 && File.Exists(Path.Combine(folder, program)));

    private static void CheckLockedKeyring(string asked)
    {
        var store = SecretStores.ForThisOs();
        Assert.True(store.IsPersistent, "The private keyring did not answer.");
        const string key = "FileCat/test/locked";
        store.Write(key, "secret", "FileCat test item");
        Assert.Equal("secret", store.ReadWithoutAsking(key));
        LockDefaultKeyring();
        var quiet = Assert.Throws<SecretStoreLockedException>(() => store.ReadWithoutAsking(key));
        Assert.Contains("keyring is locked", quiet.Message);
        Assert.False(File.Exists(asked), "A quiet read asked to unlock the keyring.");
        // A plain read asks, and the prompt goes away without an answer.
        var declined = Assert.Throws<SecretStoreLockedException>(() => store.Read(key));
        Assert.Contains("keyring is locked", declined.Message);
        Assert.True(File.Exists(asked), "A plain read did not ask to unlock the keyring.");
        // A store that is only now opened still counts a locked keyring as one that answers.
        Assert.True(SecretStores.ForThisOs().IsPersistent);
    }

    private static void LockDefaultKeyring()
    {
        nint service = secret_service_get_sync(0, 0, 0);
        Assert.NotEqual(0, service);
        nint keyring = secret_collection_for_alias_sync(service, "default", 0, 0, 0);
        Assert.NotEqual(0, keyring);
        nint list = g_list_append(0, keyring);
        Assert.Equal(1, secret_service_lock_sync(service, list, 0, 0, 0));
        g_list_free(list);
        g_object_unref(keyring);
        g_object_unref(service);
    }

    [DllImport("libsecret-1.so.0")]
    private static extern nint secret_service_get_sync(int flags, nint cancellable, nint error);

    [DllImport("libsecret-1.so.0")]
    private static extern nint secret_collection_for_alias_sync(nint service, [MarshalAs(UnmanagedType.LPUTF8Str)] string alias, int flags, nint cancellable, nint error);

    [DllImport("libsecret-1.so.0")]
    private static extern int secret_service_lock_sync(nint service, nint objects, nint cancellable, nint locked, nint error);

    [DllImport("libglib-2.0.so.0")]
    private static extern nint g_list_append(nint list, nint data);

    [DllImport("libglib-2.0.so.0")]
    private static extern void g_list_free(nint list);

    [DllImport("libgobject-2.0.so.0")]
    private static extern void g_object_unref(nint item);

    /// <summary>
    /// The real store where one answers: the macOS keychain (prompts turned off, so a locked keychain skips instead of
    /// waiting), or a Secret Service on Linux (CI starts GNOME Keyring for this test).
    /// </summary>
    [Fact]
    public void The_system_store_keeps_replaces_and_removes_a_secret()
    {
        var store = SecretStores.ForThisOs();
        if (OperatingSystem.IsMacOS()) MacKeychainStore.AllowPrompts(false);
        if (!store.IsPersistent)
        {
            // CI sets this where it started a keyring, so a broken binding fails instead of skipping.
            if (Environment.GetEnvironmentVariable("FILECAT_REQUIRE_SECRET_STORE") == "1") Assert.Fail("The system secret store did not answer.");
            Assert.Skip("No system keychain or desktop keyring answers here.");
        }
        string key = "FileCat/test/" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(store.Read(key));
            try
            {
                store.Write(key, "first pässwörd ✓", "FileCat test item");
            }
            catch (IOException ex) when (ex.HResult is MacKeychainStore.ErrSecInteractionNotAllowed or MacKeychainStore.ErrSecNoDefaultKeychain or MacKeychainStore.ErrSecAuthFailed)
            {
                Assert.Skip("The keychain is locked or missing here: " + ex.Message);
            }
            Assert.Equal("first pässwörd ✓", store.Read(key));
            store.Write(key, "second");
            Assert.Equal("second", store.Read(key));
            Assert.Equal("second", store.ReadWithoutAsking(key));
        }
        finally
        {
            store.Delete(key);
        }
        Assert.Null(store.Read(key)); // the removal ran first
    }
}
