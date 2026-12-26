using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Platform;

/// <summary>
/// The desktop's portals (org.freedesktop.portal.Desktop on the session bus), for FileCat's Flatpak: opening with the
/// system's own programs, showing an item in its file manager, its settings, and keeping it awake. Through GIO, which
/// every desktop runtime has. The first call can start the portal, and opening waits for a person who is choosing a
/// program: calls belong on a worker. Each throws an IOException that says why.
/// </summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class DesktopPortal
{
    [Technical]
    private const string Gio = "libgio-2.0.so.0", Glib = "libglib-2.0.so.0", GObject = "libgobject-2.0.so.0";
    [Technical]
    private const string Service = "org.freedesktop.portal.Desktop", DesktopPath = "/org/freedesktop/portal/desktop";
    [Technical]
    private const string OpenUri = "org.freedesktop.portal.OpenURI", Settings = "org.freedesktop.portal.Settings",
        Inhibit = "org.freedesktop.portal.Inhibit", Request = "org.freedesktop.portal.Request";
    private const int TimeoutMilliseconds = 20_000;

    private static readonly Lock Gate = new();
    private static nint _bus;
    private static int _requests;

    /// <summary>
    /// Opens a file or a folder with the program the desktop has for it, or, with <paramref name="ask"/>, with the one the
    /// person chooses in the desktop's own window.
    /// </summary>
    internal static void Open(string path, bool ask)
    {
        nint bus = Bus();
        // The portal resolves this descriptor to the system's path and refuses the request unless it is told whether the
        // file is writable, which it finds out for itself. O_PATH opens nothing: no other program sees a file opened for
        // writing, and a FIFO or a device cannot block.
        int file = OpenDescriptor(path, PathOnly);
        bool writable = access(path, 2) == 0;
        Ask(bus, "OpenFile", g_variant_new_handle(0), path, file,
            ("ask", g_variant_new_boolean(ask ? 1 : 0)), ("writable", g_variant_new_boolean(writable ? 1 : 0)));
    }

    /// <summary>Opens a web address.</summary>
    internal static void OpenAddress(string address) => Ask(Bus(), "OpenURI", Text(address), null, -1);

    /// <summary>Opens the file manager in an item's folder, with the item selected where the file manager can do that.</summary>
    internal static void ShowInFolder(string path)
    {
        nint bus = Bus();
        // A readable descriptor: the portal takes no "writable" here, and would find a path-only one writable and refuse it.
        int item = OpenDescriptor(path, NonBlocking);
        Ask(bus, "OpenDirectory", g_variant_new_handle(0), path, item);
    }

    // Response's answers: done, given up by the person, and everything else.
    private const uint Refused = 2, Gone = 3, Waiting = uint.MaxValue;

    /// <summary>
    /// Asks the desktop to open something and waits for its answer. The portal takes nearly every request and says only
    /// afterwards, with a signal, that it could not do it: a file it cannot see, or a program that did not start. Giving up
    /// in its window is no failure.
    /// </summary>
    /// <param name="target">What to open: a handle 0 for <paramref name="descriptor"/>, or an address.</param>
    private static void Ask(nint bus, [Technical] string method, nint target, string? path, int descriptor,
        [Technical] params ReadOnlySpan<(string Name, nint Value)> options)
    {
        // The portal answers at this address, so listening can begin before it is asked: its answer may overtake its reply.
        // l10n: technical (a name on the session bus)
        string token = "filecat" + Interlocked.Increment(ref _requests);
        string sender = Marshal.PtrToStringUTF8(g_dbus_connection_get_unique_name(bus)) ?? "";
        // l10n: technical (an address on the session bus)
        string answers = $"{DesktopPath}/request/{sender.TrimStart(':').Replace('.', '_')}/{token}";
        uint answer = Waiting, answered = 0, changed = 0;
        // GIO delivers the signals to this thread, in a context that nothing else uses.
        nint context = g_main_context_new();
        g_main_context_push_thread_default(context);
        try
        {
            answered = g_dbus_connection_signal_subscribe(bus, Service, Request, "Response", answers, null, 0, &Answered, (nint)(&answer), 0);
            changed = g_dbus_connection_signal_subscribe(bus, "org.freedesktop.DBus", "org.freedesktop.DBus", "NameOwnerChanged",
                "/org/freedesktop/DBus", Service, 0, &OwnerChanged, (nint)(&answer), 0);
            Free(Call(bus, DesktopPath, OpenUri, method, Tuple(Text(""), target, Options([("handle_token", Text(token)), .. options])), descriptor));
            while (Volatile.Read(ref answer) == Waiting) g_main_context_iteration(context, 1);
        }
        finally
        {
            if (answered != 0) g_dbus_connection_signal_unsubscribe(bus, answered);
            if (changed != 0) g_dbus_connection_signal_unsubscribe(bus, changed);
            // Drops what is still queued for this call, so nothing writes to its answer any more.
            g_main_context_pop_thread_default(context);
            g_main_context_unref(context);
        }
        if (answer == Gone) throw Failure(0);
        if (answer == Refused)
            throw Fault.New<IOException>((path is null ? null : FlatpakSandbox.OwnFolderNote(path)) ?? PlatformMsg.DesktopRefusedRequestText);
    }

    [UnmanagedCallersOnly]
    private static void Answered(nint bus, byte* sender, byte* path, byte* group, byte* signal, nint parameters, nint answer)
    {
        fixed (byte* type = "(ua{sv})\0"u8)
            if (g_variant_is_of_type(parameters, type) == 0) return;
        nint code = g_variant_get_child_value(parameters, 0);
        *(uint*)answer = Math.Min(g_variant_get_uint32(code), Refused);
        Free(code);
    }

    /// <summary>A portal that ended takes its open requests with it.</summary>
    [UnmanagedCallersOnly]
    private static void OwnerChanged(nint bus, byte* sender, byte* path, byte* group, byte* signal, nint parameters, nint answer)
    {
        fixed (byte* type = "(sss)\0"u8)
            if (g_variant_is_of_type(parameters, type) == 0) return;
        nint owner = g_variant_get_child_value(parameters, 2);
        if (*(byte*)g_variant_get_string(owner, 0) == 0) *(uint*)answer = Gone;
        Free(owner);
    }

    /// <summary>One of the desktop's settings, as "gsettings get" prints it; null when the desktop does not say.</summary>
    internal static string? ReadSetting(string group, string key)
    {
        nint value = 0;
        try
        {
            nint reply = Call(Bus(), DesktopPath, Settings, "Read", Tuple(Text(group), Text(key)));
            try { value = g_variant_get_child_value(reply, 0); }
            finally { Free(reply); }
            // Read wraps the value twice.
            while (value != 0 && IsVariant(value))
            {
                nint inner = g_variant_get_variant(value);
                Free(value);
                value = inner;
            }
            nint text = g_variant_print(value, 0);
            try { return Marshal.PtrToStringUTF8(text); }
            finally { g_free(text); }
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException) { return null; }
        finally { Free(value); }
    }

    /// <summary>Whether the desktop's keyring hands sandboxed programs a key for passwords of their own.</summary>
    internal static bool KeepsSecrets()
    {
        Free(Call(Bus(), DesktopPath, "org.freedesktop.DBus.Properties", "Get", Tuple(Text("org.freedesktop.portal.Secret"), Text("version"))));
        return true;
    }

    /// <summary>Keeps the computer from sleeping until <see cref="LetSleep"/> gets the handle this returns.</summary>
    internal static string KeepAwake([DisplayText] string reason)
    {
        nint reply = Call(Bus(), DesktopPath, Inhibit, "Inhibit",
            Tuple(Text(""), g_variant_new_uint32(4 | 8 /* suspend, idle */), Options(("reason", Text(reason)))));
        try
        {
            nint handle = g_variant_get_child_value(reply, 0);
            try { return Marshal.PtrToStringUTF8(g_variant_get_string(handle, 0)) ?? ""; }
            finally { Free(handle); }
        }
        finally { Free(reply); }
    }

    internal static void LetSleep(string handle) => Free(Call(Bus(), handle, Request, "Close", Tuple()));

    /// <summary>
    /// The process's own connection to the session bus. Held from the first use: the portal takes back what a client asked
    /// for once its connection is gone.
    /// </summary>
    private static nint Bus()
    {
        lock (Gate)
        {
            if (_bus != 0) return _bus;
            nint bus, error = 0;
            try { bus = g_bus_get_sync(2 /* session */, 0, out error); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                throw Fault.New<PlatformNotSupportedException>(PlatformMsg.GLibGioRequiredToReachDesktopText, ex);
            }
            if (bus == 0) throw Failure(error);
            // GIO ends a process whose session bus goes away unless it is told not to.
            g_dbus_connection_set_exit_on_close(bus, 0);
            return _bus = bus;
        }
    }

    /// <param name="descriptor">A file for the call's handle 0, which the call takes over; -1 for none.</param>
    private static nint Call(nint bus, [Technical] string path, [Technical] string group, [Technical] string method, nint parameters, int descriptor = -1)
    {
        nint files = descriptor < 0 ? 0 : g_unix_fd_list_new_from_array(&descriptor, 1);
        try
        {
            nint reply = g_dbus_connection_call_with_unix_fd_list_sync(bus, Service, path, group, method, parameters, 0, 0,
                TimeoutMilliseconds, files, 0, 0, out nint error);
            return reply != 0 ? reply : throw Failure(error);
        }
        finally { if (files != 0) g_object_unref(files); }
    }

    private static IOException Failure(nint error)
    {
        if (error == 0) return Fault.New<IOException>(PlatformMsg.DesktopDidNotAnswerText);
        nint name = g_dbus_error_get_remote_error(error);
        try
        {
            string? kind = Marshal.PtrToStringUTF8(name);
            g_dbus_error_strip_remote_error(error);
            string? text = Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message);
            if (kind is "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner" or
                "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownInterface")
                return Fault.New<IOException>(PlatformMsg.DesktopHasNoPortalText);
            if (string.IsNullOrWhiteSpace(text)) return Fault.New<IOException>(PlatformMsg.DesktopRefusedRequestText);
            // l10n: technical (the desktop's own message)
            return new IOException(text.TrimEnd('.') + ".");
        }
        finally
        {
            g_free(name);
            g_error_free(error);
        }
    }

    // open(2) flags that x64 and ARM64 share.
    private const int PathOnly = 0x200000, NonBlocking = 0x800, CloseOnExec = 0x80000;

    private static int OpenDescriptor(string path, int flags)
    {
        int descriptor = open(path, flags | CloseOnExec);
        // l10n: technical (the system's own message)
        return descriptor >= 0 ? descriptor
            : throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()).Message.TrimEnd('.') + ".");
    }

    private static nint Text([Technical] string value) => g_variant_new_string(value);

    private static nint Tuple(params ReadOnlySpan<nint> values)
    {
        fixed (nint* first = values) return g_variant_new_tuple(first, (nuint)values.Length);
    }

    private static nint Options([Technical] params ReadOnlySpan<(string Name, nint Value)> options)
    {
        Span<nint> entries = stackalloc nint[options.Length + 1];
        for (int i = 0; i < options.Length; i++)
            entries[i] = g_variant_new_dict_entry(Text(options[i].Name), g_variant_new_variant(options[i].Value));
        fixed (byte* type = "{sv}\0"u8)
        fixed (nint* first = entries) return g_variant_new_array(type, first, (nuint)options.Length);
    }

    private static bool IsVariant(nint value)
    {
        fixed (byte* type = "v\0"u8) return g_variant_is_of_type(value, type) != 0;
    }

    private static void Free(nint value)
    {
        if (value != 0) g_variant_unref(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GError { public readonly uint Domain; public readonly int Code; public readonly nint Message; }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int open(string path, int flags);
    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)] private static partial int access(string path, int mode);
    [LibraryImport(Gio)] private static partial nint g_bus_get_sync(int kind, nint cancellable, out nint error);
    [LibraryImport(Gio)] private static partial void g_dbus_connection_set_exit_on_close(nint connection, int exit);
    [LibraryImport(Gio)] private static partial nint g_dbus_connection_get_unique_name(nint connection);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial uint g_dbus_connection_signal_subscribe(
        nint connection, [Technical] string sender, [Technical] string group, [Technical] string member, string path, [Technical] string? argument, int flags,
        delegate* unmanaged<nint, byte*, byte*, byte*, byte*, nint, nint, void> callback, nint data, nint free);
    [LibraryImport(Gio)] private static partial void g_dbus_connection_signal_unsubscribe(nint connection, uint subscription);
    [LibraryImport(Gio)] private static partial nint g_unix_fd_list_new_from_array(int* descriptors, int count);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_dbus_connection_call_with_unix_fd_list_sync(
        nint connection, string service, string path, string group, string method, nint parameters, nint replyType, int flags, int timeout,
        nint files, nint replyFiles, nint cancellable, out nint error);
    [LibraryImport(Gio)] private static partial nint g_dbus_error_get_remote_error(nint error);
    [LibraryImport(Gio)] private static partial int g_dbus_error_strip_remote_error(nint error);
    [LibraryImport(GObject)] private static partial void g_object_unref(nint instance);
    [LibraryImport(Glib)] private static partial nint g_main_context_new();
    [LibraryImport(Glib)] private static partial void g_main_context_push_thread_default(nint context);
    [LibraryImport(Glib)] private static partial void g_main_context_pop_thread_default(nint context);
    [LibraryImport(Glib)] private static partial int g_main_context_iteration(nint context, int mayBlock);
    [LibraryImport(Glib)] private static partial void g_main_context_unref(nint context);
    [LibraryImport(Glib)] private static partial void g_error_free(nint error);
    [LibraryImport(Glib)] private static partial void g_free(nint memory);
    [LibraryImport(Glib, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_variant_new_string(string value);
    [LibraryImport(Glib)] private static partial nint g_variant_new_boolean(int value);
    [LibraryImport(Glib)] private static partial nint g_variant_new_uint32(uint value);
    [LibraryImport(Glib)] private static partial nint g_variant_new_handle(int index);
    [LibraryImport(Glib)] private static partial nint g_variant_new_variant(nint value);
    [LibraryImport(Glib)] private static partial nint g_variant_new_dict_entry(nint key, nint value);
    [LibraryImport(Glib)] private static partial nint g_variant_new_array(byte* type, nint* values, nuint count);
    [LibraryImport(Glib)] private static partial nint g_variant_new_tuple(nint* values, nuint count);
    [LibraryImport(Glib)] private static partial nint g_variant_get_child_value(nint value, nuint index);
    [LibraryImport(Glib)] private static partial nint g_variant_get_variant(nint value);
    [LibraryImport(Glib)] private static partial nint g_variant_get_string(nint value, nint length);
    [LibraryImport(Glib)] private static partial uint g_variant_get_uint32(nint value);
    [LibraryImport(Glib)] private static partial int g_variant_is_of_type(nint value, byte* type);
    [LibraryImport(Glib)] private static partial nint g_variant_print(nint value, int annotate);
    [LibraryImport(Glib)] private static partial void g_variant_unref(nint value);
}
