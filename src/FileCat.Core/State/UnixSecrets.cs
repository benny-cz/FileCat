using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FileCat.Core.Diagnostics;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.State;

/// <summary>The secret store for the OS FileCat runs on, where Core can reach one (Windows' store lives in its adapter).</summary>
public static class SecretStores
{
    public static ISecretStore ForThisOs() =>
        OperatingSystem.IsMacOS() ? new MacKeychainStore()
        : OperatingSystem.IsLinux() && SecretServiceStore.TryCreate() is { } keyring ? keyring
        : new SessionSecretStore();
}

/// <summary>
/// An OS store whose calls may wait for the user (a keychain or keyring unlock prompt). Calls run one at a time, in order,
/// on the thread pool: removals never block the caller, and a later read or write waits for them. Read and write are
/// called by connections on worker threads; failures surface as <see cref="IOException"/>.
/// </summary>
public abstract class SerialSecretStore : ISecretStore
{
    private readonly object _order = new();
    private Task _tail = Task.CompletedTask;

    public abstract bool IsPersistent { get; }

    /// <summary>
    /// How long a read or write may wait for the store, a person's unlock prompt included. A store that never answers a
    /// cancelled prompt (oo7, Fedora 45's Secret Service, 18 December 2026) would otherwise hold the connection that asked,
    /// and every later call queued behind it, for good.
    /// </summary>
    protected virtual TimeSpan AnswerLimit => TimeSpan.FromMinutes(2);

    /// <summary>The store as the person knows it, for the message when it does not answer.</summary>
    protected virtual SecretStoreKind Kind => SecretStoreKind.PasswordStore;

    public string? Read(string key) => Run(() => ReadCore(key));

    public string? ReadWithoutAsking(string key) => Run(() => ReadWithoutAskingCore(key));

    public void Write(string key, string secret, string? label = null) =>
        Run(() =>
        {
            WriteCore(key, secret, label ?? "FileCat: " + key); // l10n: stored-form (the item's label in the system's store)
            return true;
        });

    public void Delete(string key) =>
        Enqueue(() =>
        {
            try { DeleteCore(key); }
            catch (Exception ex) { AppLog.Warn("Could not remove a saved secret", ex); }
            return true;
        });

    protected abstract string? ReadCore(string key);

    /// <summary><see cref="ISecretStore.ReadWithoutAsking"/>; the default suits a store whose reads never ask.</summary>
    protected virtual string? ReadWithoutAskingCore(string key) => ReadCore(key);

    protected abstract void WriteCore(string key, string secret, string label);

    protected abstract void DeleteCore(string key);

    /// <summary>Runs after every earlier call.</summary>
    protected Task<T> Enqueue<T>(Func<T> call)
    {
        lock (_order)
        {
            var next = _tail.ContinueWith(_ => call(), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
            _tail = next;
            return next;
        }
    }

    private T Run<T>(Func<T> call)
    {
        var pending = Enqueue(call);
        try
        {
            if (Task.WaitAny([pending], AnswerLimit) < 0)
            {
                // The unanswered call keeps its thread until the store answers, if it ever does; later calls stop
                // waiting for it (one already queued behind it gives up in its own time).
                lock (_order)
                    if (ReferenceEquals(_tail, pending)) _tail = Task.CompletedTask;
                throw Fault.New<IOException>(StateMsg.StoreDidNotAnswerText(Kind, AnswerLimit));
            }
            return pending.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not IOException)
        {
            // A missing symbol or a native quirk must not end a connection attempt: it is one more store failure.
            throw Fault.New<IOException>(ErrorText.ForPeople(ex), ex);
        }
    }
}

/// <summary>
/// macOS: generic passwords in the user's default (login) keychain through the Security framework, under the service
/// "FileCat", so they appear in Keychain Access with the connection's name.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacKeychainStore : SerialSecretStore
{
    [Technical]
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    [Technical]
    private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [Technical]
    private const string Service = "FileCat";
    internal const int ErrSecItemNotFound = -25300, ErrSecDuplicateItem = -25299;
    internal const int ErrSecInteractionNotAllowed = -25308, ErrSecNoDefaultKeychain = -25307;
    /// <summary>A keychain that could not be unlocked; macOS 26 reports a locked keychain so when prompts are off (an SSH session).</summary>
    internal const int ErrSecAuthFailed = -25293;
    /// <summary>The person cancelled the keychain's prompt.</summary>
    internal const int ErrSecUserCanceled = -128;

    private static readonly Lazy<Symbols> Cf = new(() => new Symbols());

    public override bool IsPersistent => true;

    protected override SecretStoreKind Kind => SecretStoreKind.Keychain;

    protected override string? ReadCore(string key)
    {
        var s = Cf.Value;
        using var bag = new CfBag();
        nint query = bag.Dictionary(
            (s.Class, s.GenericPassword), (s.Service, bag.String(Service)), (s.Account, bag.String(key)),
            (s.ReturnData, s.True), (s.MatchLimit, s.MatchLimitOne));
        nint data = 0;
        int status = SecItemCopyMatching(query, &data);
        if (status == ErrSecItemNotFound) return null;
        Check(status, SecretAction.Read);
        try
        {
            return Encoding.UTF8.GetString(new ReadOnlySpan<byte>(CFDataGetBytePtr(data), checked((int)CFDataGetLength(data))));
        }
        finally
        {
            CFRelease(data);
        }
    }

    protected override string? ReadWithoutAskingCore(string key)
    {
        // The switch is the whole process's, but the store's calls run one at a time, so no other call is refused its prompt.
        bool before = PromptsAllowed;
        AllowPrompts(false);
        try { return ReadCore(key); }
        finally { AllowPrompts(before); }
    }

    protected override void WriteCore(string key, string secret, string label)
    {
        var s = Cf.Value;
        using var bag = new CfBag();
        nint service = bag.String(Service), account = bag.String(key), name = bag.String(label), data = bag.Data(secret);
        int status = SecItemAdd(bag.Dictionary(
            (s.Class, s.GenericPassword), (s.Service, service), (s.Account, account), (s.Label, name), (s.ValueData, data)), null);
        if (status == ErrSecDuplicateItem)
        {
            status = SecItemUpdate(
                bag.Dictionary((s.Class, s.GenericPassword), (s.Service, service), (s.Account, account)),
                bag.Dictionary((s.ValueData, data), (s.Label, name)));
        }
        Check(status, SecretAction.Save);
    }

    protected override void DeleteCore(string key)
    {
        var s = Cf.Value;
        using var bag = new CfBag();
        int status = SecItemDelete(bag.Dictionary((s.Class, s.GenericPassword), (s.Service, bag.String(Service)), (s.Account, bag.String(key))));
        if (status != ErrSecItemNotFound) Check(status, SecretAction.Remove);
    }

    /// <summary>Whether macOS may ask the person to unlock a keychain or to let this program read an item.</summary>
    internal static bool PromptsAllowed
    {
        get
        {
            byte allowed = 1;
            SecKeychainGetUserInteractionAllowed(&allowed);
            return allowed != 0;
        }
    }

    /// <summary>Tests turn unlock prompts off, so a locked keychain fails instead of waiting for someone to answer.</summary>
    internal static void AllowPrompts(bool allowed) => SecKeychainSetUserInteractionAllowed(allowed ? (byte)1 : (byte)0);

    private static void Check(int status, SecretAction action)
    {
        if (status == 0) return;
        var detail = StateMsg.KeychainErrorText(status);
        nint text = SecCopyErrorMessageString(status, 0);
        if (text != 0)
        {
            try { detail = StateMsg.KeychainMessageErrorText(CfBag.ToManaged(text), status); }
            finally { CFRelease(text); }
        }
        var problem = StateMsg.MacOSKeychainCouldNotText(action, detail);
        throw status is ErrSecUserCanceled or ErrSecAuthFailed or ErrSecInteractionNotAllowed
            ? new SecretStoreLockedException(problem) { HResult = status }
            : Fault.Attach(new IOException(problem.ToString()) { HResult = status }, problem);
    }

    /// <summary>The Security and Core Foundation constants a query needs.</summary>
    private sealed class Symbols
    {
        public readonly nint Class, GenericPassword, Service, Account, Label, ValueData, ReturnData, MatchLimit, MatchLimitOne, True;
        public readonly nint KeyCallBacks, ValueCallBacks;

        public Symbols()
        {
            nint security = NativeLibrary.Load(SecurityFramework), cf = NativeLibrary.Load(CoreFoundationFramework);
            // CFStringRef constants are variables holding the object; the callback tables are the structures themselves.
            static nint Constant(nint library, [Technical] string name) => *(nint*)NativeLibrary.GetExport(library, name);
            Class = Constant(security, "kSecClass");
            GenericPassword = Constant(security, "kSecClassGenericPassword");
            Service = Constant(security, "kSecAttrService");
            Account = Constant(security, "kSecAttrAccount");
            Label = Constant(security, "kSecAttrLabel");
            ValueData = Constant(security, "kSecValueData");
            ReturnData = Constant(security, "kSecReturnData");
            MatchLimit = Constant(security, "kSecMatchLimit");
            MatchLimitOne = Constant(security, "kSecMatchLimitOne");
            True = Constant(cf, "kCFBooleanTrue");
            KeyCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryKeyCallBacks");
            ValueCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryValueCallBacks");
        }
    }

    /// <summary>The Core Foundation objects made for one call, released together.</summary>
    private sealed class CfBag : IDisposable
    {
        private readonly List<nint> _owned = [];

        public nint String(string value)
        {
            fixed (char* chars = value)
                return Own(CFStringCreateWithCharacters(0, chars, value.Length));
        }

        public nint Data(string secret)
        {
            var bytes = Encoding.UTF8.GetBytes(secret);
            try
            {
                fixed (byte* p = bytes)
                    return Own(CFDataCreate(0, p, bytes.Length));
            }
            finally
            {
                Array.Clear(bytes);
            }
        }

        public nint Dictionary(params ReadOnlySpan<(nint Key, nint Value)> pairs)
        {
            var keys = stackalloc nint[pairs.Length];
            var values = stackalloc nint[pairs.Length];
            for (int i = 0; i < pairs.Length; i++)
            {
                keys[i] = pairs[i].Key;
                values[i] = pairs[i].Value;
            }
            return Own(CFDictionaryCreate(0, keys, values, pairs.Length, Cf.Value.KeyCallBacks, Cf.Value.ValueCallBacks));
        }

        public static string ToManaged(nint text)
        {
            var chars = new char[CFStringGetLength(text)];
            fixed (char* p = chars)
                CFStringGetCharacters(text, new CfRange(0, chars.Length), p);
            return new string(chars);
        }

        private nint Own(nint cf)
        {
            if (cf == 0) throw Fault.New<IOException>(StateMsg.MacOSKeychainCouldNotUsedCoreText);
            _owned.Add(cf);
            return cf;
        }

        public void Dispose()
        {
            foreach (var cf in _owned) CFRelease(cf);
            _owned.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CfRange(nint Location, nint Length);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemCopyMatching(nint query, nint* result);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemAdd(nint attributes, nint* result);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemUpdate(nint query, nint attributesToUpdate);

    [LibraryImport(SecurityFramework)]
    private static partial int SecItemDelete(nint query);

    [LibraryImport(SecurityFramework)]
    private static partial nint SecCopyErrorMessageString(int status, nint reserved);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainSetUserInteractionAllowed(byte state);

    [LibraryImport(SecurityFramework)]
    private static partial int SecKeychainGetUserInteractionAllowed(byte* state);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFStringCreateWithCharacters(nint allocator, char* chars, nint length);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFDataCreate(nint allocator, byte* bytes, nint length);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallBacks, nint valueCallBacks);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFDataGetLength(nint data);

    [LibraryImport(CoreFoundationFramework)]
    private static partial byte* CFDataGetBytePtr(nint data);

    [LibraryImport(CoreFoundationFramework)]
    private static partial nint CFStringGetLength(nint text);

    [LibraryImport(CoreFoundationFramework)]
    private static partial void CFStringGetCharacters(nint text, CfRange range, char* buffer);

    [LibraryImport(CoreFoundationFramework)]
    private static partial void CFRelease(nint cf);
}

/// <summary>
/// What a libsecret error means to the person whose password it concerns. The raw D-Bus text ("Object does not exist at
/// path /org/freedesktop/secrets/collection/login") went to the screen when GNOME's "Choose password for new keyring"
/// prompt was cancelled on a desktop that signs in automatically and so has no login keyring yet; the log keeps it.
/// </summary>
internal static class KeyringErrors
{
    /// <summary>GDBusError's UnknownMethod and UnknownObject, as a Secret Service answers for a collection it does not have.</summary>
    private const int DBusUnknownMethod = 19, DBusUnknownObject = 41;
    /// <summary>SecretError's IS_LOCKED and NO_SUCH_OBJECT.</summary>
    private const int SecretIsLocked = 2, SecretNoSuchObject = 3;
    /// <summary>GIOErrorEnum's FAILED and CANCELLED.</summary>
    private const int IoFailed = 0, IoCancelled = 19;

    /// <summary>
    /// In a sandbox: the desktop's portal gave libsecret no key for its items ("user interaction failed"), because the
    /// person closed the prompt or the keyring said no.
    /// </summary>
    public static bool IsKeyWithheld(string? domain, int code) => domain == "g-io-error-quark" && code is IoFailed or IoCancelled;

    /// <summary>What to tell the user; <paramref name="message"/> is the keyring's own text, null when it gave none.</summary>
    public static LocalizedText Describe(SecretAction action, string? domain, int code, string? message)
    {
        // The collection's object path is the same in every language; the server's message around it is not. KDE's
        // ksecretd names the default alias instead when the wallet's creation was cancelled (Fedora 45 KDE, 18 December 2026).
        bool missingCollection = domain == "g-dbus-error-quark" && code is DBusUnknownMethod or DBusUnknownObject &&
                                 message is not null &&
                                 (message.Contains("/org/freedesktop/secrets/collection/", StringComparison.Ordinal) ||
                                  message.Contains("/org/freedesktop/secrets/aliases/", StringComparison.Ordinal));
        return (domain, code) switch
        {
            _ when missingCollection => StateMsg.DesktopKeyringHasNoKeyringText(action),
            ("secret-error-quark", SecretNoSuchObject) => StateMsg.DesktopKeyringHasNoKeyringText(action),
            ("secret-error-quark", SecretIsLocked) => StateMsg.DesktopKeyringStayedLockedText(action),
            ("g-io-error-quark", IoCancelled) => StateMsg.DesktopKeyringWasCancelledText(action),
            _ => StateMsg.DesktopKeyringCouldNotText(action, message is null ? StateMsg.UnknownErrorText : LocalizedText.Of(MessageArg.Text(message))),
        };
    }
}

/// <summary>
/// Linux: the freedesktop Secret Service (GNOME Keyring, KWallet, KeePassXC) through libsecret. Items belong to FileCat's
/// own schema and carry the attributes application=filecat and key=…, so password managers show them as FileCat's.
/// In FileCat's Flatpak libsecret keeps them in a file of the app's own instead, under a key that the desktop's keyring
/// hands out through a portal.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class SecretServiceStore : SerialSecretStore
{
    [Technical]
    private const string SchemaName = "io.github.benny-cz.filecat.Secret";
    [Technical]
    private const string ProbeKey = "FileCat/probe";

    private readonly delegate* unmanaged<nint, nint, byte*, byte*, byte*, nint, nint*, int> _store;
    private readonly delegate* unmanaged<nint, nint, nint, nint*, nint> _lookup;
    private readonly delegate* unmanaged<nint, nint, nint, nint*, int> _clear;
    private readonly delegate* unmanaged<nint, void> _passwordFree;
    private readonly delegate* unmanaged<int, nint, nint*, nint> _serviceGet;
    private readonly delegate* unmanaged<nint, byte*, int, nint, nint*, nint> _collectionForAlias;
    private readonly delegate* unmanaged<nint, nint, nint, int, nint, nint*, nint> _search;
    private readonly delegate* unmanaged<nint, int> _collectionLocked, _itemLocked;
    private readonly delegate* unmanaged<nint, void> _objectUnref, _listFree;
    private readonly delegate* unmanaged<nint, nint, nint> _hashTableNew;
    private readonly delegate* unmanaged<nint, nint, nint, int> _hashTableInsert;
    private readonly delegate* unmanaged<nint, void> _hashTableUnref;
    private readonly delegate* unmanaged<nint, void> _errorFree;
    private readonly delegate* unmanaged<uint, nint> _quarkToString;
    private readonly nint _strHash, _strEqual, _schema;
    private readonly Lazy<Task<bool>> _available;
    private readonly bool _sandboxed = Platform.FlatpakSandbox.IsActive;
    private bool _opened;

    private SecretServiceStore(nint secret, nint glib, nint gobject)
    {
        _store = (delegate* unmanaged<nint, nint, byte*, byte*, byte*, nint, nint*, int>)NativeLibrary.GetExport(secret, "secret_password_storev_sync");
        _lookup = (delegate* unmanaged<nint, nint, nint, nint*, nint>)NativeLibrary.GetExport(secret, "secret_password_lookupv_sync");
        _clear = (delegate* unmanaged<nint, nint, nint, nint*, int>)NativeLibrary.GetExport(secret, "secret_password_clearv_sync");
        _passwordFree = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(secret, "secret_password_free");
        _serviceGet = (delegate* unmanaged<int, nint, nint*, nint>)NativeLibrary.GetExport(secret, "secret_service_get_sync");
        _collectionForAlias = (delegate* unmanaged<nint, byte*, int, nint, nint*, nint>)NativeLibrary.GetExport(secret, "secret_collection_for_alias_sync");
        _collectionLocked = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(secret, "secret_collection_get_locked");
        _search = (delegate* unmanaged<nint, nint, nint, int, nint, nint*, nint>)NativeLibrary.GetExport(secret, "secret_service_search_sync");
        _itemLocked = (delegate* unmanaged<nint, int>)NativeLibrary.GetExport(secret, "secret_item_get_locked");
        _objectUnref = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(gobject, "g_object_unref");
        _listFree = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_list_free");
        _hashTableNew = (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(glib, "g_hash_table_new");
        _hashTableInsert = (delegate* unmanaged<nint, nint, nint, int>)NativeLibrary.GetExport(glib, "g_hash_table_insert");
        _hashTableUnref = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_hash_table_unref");
        _errorFree = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(glib, "g_error_free");
        _quarkToString = (delegate* unmanaged<uint, nint>)NativeLibrary.GetExport(glib, "g_quark_to_string");
        _strHash = NativeLibrary.GetExport(glib, "g_str_hash");
        _strEqual = NativeLibrary.GetExport(glib, "g_str_equal");
        _schema = Schema.Value;
        _available = new(() => Enqueue(Probe));
    }

    /// <summary>Null when libsecret is not installed.</summary>
    public static SecretServiceStore? TryCreate()
    {
        if (!NativeLibrary.TryLoad("libsecret-1.so.0", out var secret) || !NativeLibrary.TryLoad("libglib-2.0.so.0", out var glib) ||
            !NativeLibrary.TryLoad("libgobject-2.0.so.0", out var gobject)) return null;
        try
        {
            return new SecretServiceStore(secret, glib, gobject);
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    protected override SecretStoreKind Kind => SecretStoreKind.DesktopKeyring;

    /// <summary>
    /// Whether a Secret Service answers on the session bus. Asked once, when first needed (the connection dialog), and
    /// waited for at most a few seconds; a service that answers later counts from then on.
    /// </summary>
    public override bool IsPersistent
    {
        get
        {
            var probe = _available.Value;
            return probe.Wait(TimeSpan.FromSeconds(3)) && probe.Result;
        }
    }

    private bool Probe()
    {
        try
        {
            // The portal's key can take unlocking the keyring, which a question about saving must not.
            if (_sandboxed) return Platform.DesktopPortal.KeepsSecrets();
            // A locked keyring has answered. Otherwise an item that does not exist: answered without unlocking anything.
            if (!KeyringIsLocked()) Lookup(ProbeKey);
            return true;
        }
        catch (IOException ex)
        {
            AppLog.Info("No Secret Service answered; saved passwords last for the session only: " + Fault.English(ex));
            return false;
        }
    }

    protected override string? ReadCore(string key)
    {
        string? secret = Lookup(key);
        // libsecret returns nothing both when no secret was saved and when the person cancelled the prompt to unlock it.
        if (secret is null) ThrowIfLocked(key);
        return secret;
    }

    protected override string? ReadWithoutAskingCore(string key)
    {
        // The portal does not say whether its key would take unlocking the keyring. libsecret asks for it once.
        if (_sandboxed && !_opened)
            throw new SecretStoreLockedException(StateMsg.FlatpakCannotTellWhetherKeyringAsksText);
        ThrowIfLocked(key); // a lookup asks to unlock the item it finds
        return Lookup(key);
    }

    /// <summary>
    /// Fails when the keyring that holds the key's item is locked, without asking to unlock it. The default keyring, where
    /// FileCat saves, comes first: some services find nothing in a locked keyring, and KeePassXC asks to be unlocked for a
    /// search already.
    /// </summary>
    private void ThrowIfLocked(string key)
    {
        if (KeyringIsLocked() || ItemIsLocked(key))
            throw new SecretStoreLockedException(StateMsg.DesktopKeyringLockedText);
    }

    /// <summary>Whether the default keyring is locked; false when that cannot be told, since a lookup then says what is wrong.</summary>
    private bool KeyringIsLocked()
    {
        if (_sandboxed) return false; // out of the sandbox's reach, and not where its items are
        nint service = Service();
        if (service == 0) return false;
        nint error = 0, keyring;
        fixed (byte* alias = "default\0"u8)
            keyring = _collectionForAlias(service, alias, 0, 0, &error);
        if (error != 0) _errorFree(error);
        _objectUnref(service);
        if (keyring == 0) return false;
        bool locked = _collectionLocked(keyring) != 0;
        _objectUnref(keyring);
        return locked;
    }

    /// <summary>Whether the item saved for a key is in a locked keyring; a search, unlike a lookup, does not unlock it.</summary>
    private bool ItemIsLocked(string key)
    {
        if (_sandboxed) return false;
        nint service = Service();
        if (service == 0) return false;
        using var attributes = new Attributes(this, key);
        nint error = 0;
        // Without flags at most one item comes back, and a locked one only when no unlocked one matches.
        nint found = _search(service, _schema, attributes.Table, 0, 0, &error);
        if (error != 0) _errorFree(error);
        _objectUnref(service);
        if (found == 0) return false;
        nint item = *(nint*)found; // GList: data first
        bool locked = _itemLocked(item) != 0;
        _objectUnref(item);
        _listFree(found);
        return locked;
    }

    /// <summary>
    /// libsecret's connection to the keyring, to be released, or 0. Its functions say they take none and use this one, but
    /// secret_collection_for_alias_sync fails then (libsecret 0.21).
    /// </summary>
    private nint Service()
    {
        nint error = 0;
        nint service = _serviceGet(0, 0, &error);
        if (error != 0) _errorFree(error);
        return service;
    }

    private string? Lookup(string key)
    {
        using var attributes = new Attributes(this, key);
        nint error = 0;
        nint password = _lookup(_schema, attributes.Table, 0, &error);
        ThrowOnError(error, SecretAction.Read);
        _opened = true;
        if (password == 0) return null;
        try
        {
            return Marshal.PtrToStringUTF8(password);
        }
        finally
        {
            _passwordFree(password); // clears the memory before freeing it
        }
    }

    protected override void WriteCore(string key, string secret, string label)
    {
        using var attributes = new Attributes(this, key);
        var name = NulTerminated(label);
        var password = NulTerminated(secret);
        try
        {
            fixed (byte* n = name)
            fixed (byte* p = password)
            {
                nint error = 0;
                int stored = _store(_schema, attributes.Table, null, n, p, 0, &error); // null: the default collection
                ThrowOnError(error, SecretAction.Save);
                if (stored == 0) throw Fault.New<IOException>(StateMsg.DesktopKeyringDidNotSaveSecretText);
                _opened = true;
            }
        }
        finally
        {
            Array.Clear(password);
        }
    }

    protected override void DeleteCore(string key)
    {
        using var attributes = new Attributes(this, key);
        nint error = 0;
        _clear(_schema, attributes.Table, 0, &error); // false without an error: nothing was saved
        ThrowOnError(error, SecretAction.Remove);
    }

    private static byte[] NulTerminated(string text)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        return bytes;
    }

    private void ThrowOnError(nint error, SecretAction action)
    {
        if (error == 0) return;
        // GError: GQuark domain, gint code, gchar *message.
        string? domain = Marshal.PtrToStringUTF8(_quarkToString(*(uint*)error));
        int code = *(int*)(error + 4);
        string? message = Marshal.PtrToStringUTF8(*(nint*)(error + 8));
        _errorFree(error);
        AppLog.Info($"The desktop keyring refused {action} ({domain} {code}): {message ?? "unknown error"}");
        if (_sandboxed && KeyringErrors.IsKeyWithheld(domain, code))
            throw new SecretStoreLockedException(StateMsg.DesktopKeyringLockedOrNotSetUpText(action));
        throw Fault.New<IOException>(KeyringErrors.Describe(action, domain, code, message));
    }

    /// <summary>
    /// SecretSchema: the name, flags, 32 attribute slots {name, type} ending at the first empty one, then private fields.
    /// Built once and kept for the process (libsecret reads it on every call).
    /// </summary>
    private static readonly Lazy<nint> Schema = new(() =>
    {
        const int attributeSlots = 32, size = 8 + 8 + attributeSlots * 16 + 8 + 7 * 8;
        var schema = (byte*)NativeMemory.AllocZeroed(size);
        *(nint*)schema = Marshal.StringToCoTaskMemUTF8(SchemaName);
        // Flags stay SECRET_SCHEMA_NONE: items also carry xdg:schema, and lookups match it.
        var slots = schema + 16;
        *(nint*)slots = Marshal.StringToCoTaskMemUTF8("application"); // type 0: SECRET_SCHEMA_ATTRIBUTE_STRING
        *(nint*)(slots + 16) = Marshal.StringToCoTaskMemUTF8("key");
        return (nint)schema;
    });

    /// <summary>A GHashTable of the item's attributes, and the strings it points to.</summary>
    private sealed class Attributes : IDisposable
    {
        private readonly SecretServiceStore _owner;
        private readonly List<nint> _strings = [];

        public Attributes(SecretServiceStore owner, string key)
        {
            _owner = owner;
            Table = owner._hashTableNew(owner._strHash, owner._strEqual);
            Add("application", "filecat");
            Add("key", key);
        }

        public nint Table { get; }

        private void Add([Technical] string name, [Technical] string value)
        {
            nint n = Marshal.StringToCoTaskMemUTF8(name), v = Marshal.StringToCoTaskMemUTF8(value);
            _strings.Add(n);
            _strings.Add(v);
            _owner._hashTableInsert(Table, n, v);
        }

        public void Dispose()
        {
            _owner._hashTableUnref(Table);
            foreach (var s in _strings) Marshal.FreeCoTaskMem(s);
        }
    }
}
