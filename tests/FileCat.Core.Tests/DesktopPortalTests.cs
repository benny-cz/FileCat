using System.Diagnostics;
using System.Text.Json;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Tests;

/// <summary>
/// What FileCat's Flatpak asks of the desktop's portals, against a stand-in portal on a private session bus. It needs
/// Python's GObject bindings and dbus-daemon, as a desktop has them; eng/validation/flatpak-sandbox-journey.py asks the
/// real portal.
/// </summary>
public sealed class DesktopPortalTests : IDisposable
{
    // Prints the bus's address, then "ready", then every call it gets as one JSON line. It ends with its input.
    private const string StandIn = """"
        import fcntl, json, os, sys
        import gi
        gi.require_version("Gio", "2.0")
        from gi.repository import Gio, GLib

        FILE = "<arg type='s' direction='in'/><arg type='h' direction='in'/><arg type='a{sv}' direction='in'/><arg type='o' direction='out'/>"
        PORTAL = f"""<node>
          <interface name='org.freedesktop.portal.OpenURI'>
            <method name='OpenFile'>{FILE}</method><method name='OpenDirectory'>{FILE}</method>
            <method name='OpenURI'><arg type='s' direction='in'/><arg type='s' direction='in'/><arg type='a{{sv}}' direction='in'/><arg type='o' direction='out'/></method>
          </interface>
          <interface name='org.freedesktop.portal.Settings'>
            <method name='Read'><arg type='s' direction='in'/><arg type='s' direction='in'/><arg type='v' direction='out'/></method>
          </interface>
          <interface name='org.freedesktop.portal.Inhibit'>
            <method name='Inhibit'><arg type='s' direction='in'/><arg type='u' direction='in'/><arg type='a{{sv}}' direction='in'/><arg type='o' direction='out'/></method>
          </interface>
          <interface name='org.freedesktop.portal.Secret'><property name='version' type='u' access='read'/></interface></node>"""
        REQUEST = "<node><interface name='org.freedesktop.portal.Request'><method name='Close'/></interface></node>"
        HANDLE = "/org/freedesktop/portal/desktop/request/1/2"
        SETTINGS = {"icon-theme": GLib.Variant("s", "Yaru-dark"), "enable-animations": GLib.Variant("b", False)}

        def answer(connection, sender, path, group, method, parameters, invocation):
            values = parameters.unpack()
            seen = {"method": method, "options": values[-1] if values and isinstance(values[-1], dict) else {}}
            if method in ("OpenFile", "OpenDirectory"):
                descriptor = invocation.get_message().get_unix_fd_list().get(values[1])
                seen["file"] = os.readlink(f"/proc/self/fd/{descriptor}")
                seen["pathOnly"] = bool(fcntl.fcntl(descriptor, fcntl.F_GETFL) & os.O_PATH)
            elif method in ("OpenURI", "Inhibit"):
                seen["value"] = str(values[1])
            elif method == "Close":
                seen["file"] = path
            print(json.dumps(seen), flush=True)
            name = seen.get("file", "") + seen.get("value", "")
            token = seen["options"].get("handle_token")
            handle = f"/org/freedesktop/portal/desktop/request/{sender[1:].replace('.', '_')}/{token}" if token else HANDLE
            def respond():
                answer = 2 if "denied" in name else 1 if "given up" in name else 0
                connection.emit_signal(None, handle, "org.freedesktop.portal.Request", "Response", GLib.Variant("(ua{sv})", (answer, {})))
            if method == "Read":
                if values[1] in SETTINGS:
                    # The portal wraps the value twice.
                    invocation.return_value(GLib.Variant.new_tuple(GLib.Variant.new_variant(GLib.Variant.new_variant(SETTINGS[values[1]]))))
                else:
                    invocation.return_dbus_error("org.freedesktop.portal.Error.NotFound", "Requested setting not found")
            elif method == "Close":
                invocation.return_value(None)
            elif "refused" in name:
                invocation.return_dbus_error("org.freedesktop.portal.Error.NotAllowed", "This file is not for opening")
            elif "portal ends" in name:
                invocation.return_value(GLib.Variant("(o)", (handle,)))
                GLib.timeout_add(300, loop.quit)
            elif method == "OpenURI":
                respond()  # the answer may come before the reply
                invocation.return_value(GLib.Variant("(o)", (handle,)))
            else:
                invocation.return_value(GLib.Variant("(o)", (handle,)))
                if method != "Inhibit": GLib.timeout_add(300, respond)

        bus = Gio.TestDBus.new(Gio.TestDBusFlags.NONE)
        bus.up()
        print(bus.get_bus_address(), flush=True)
        connection = Gio.DBusConnection.new_for_address_sync(bus.get_bus_address(),
            Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT | Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION, None, None)
        for interface in Gio.DBusNodeInfo.new_for_xml(PORTAL).interfaces:
            connection.register_object("/org/freedesktop/portal/desktop", interface, answer, lambda *_: GLib.Variant("u", 1), None)
        connection.register_object(HANDLE, Gio.DBusNodeInfo.new_for_xml(REQUEST).interfaces[0], answer, None, None)
        loop = GLib.MainLoop()
        if sys.argv[1] == "portal":
            Gio.bus_own_name_on_connection(connection, "org.freedesktop.portal.Desktop", Gio.BusNameOwnerFlags.NONE,
                lambda *_: print("ready", flush=True), lambda *_: loop.quit())
        else:
            print("ready", flush=True)
        GLib.io_add_watch(sys.stdin, GLib.IOCondition.HUP | GLib.IOCondition.IN, lambda *_: loop.quit())
        loop.run()
        connection.close_sync(None)
        bus.down()
        """";

    private readonly TempDir _dir = new();
    private readonly List<JsonElement> _calls = [];
    private Process? _portal;
    private string _address = "";

    public void Dispose()
    {
        if (_portal is { } portal)
        {
            portal.StandardInput.Close();
            if (!portal.WaitForExit(10_000)) portal.Kill(entireProcessTree: true);
            portal.Dispose();
        }
        _dir.Dispose();
    }

    [Fact]
    public async Task Files_folders_and_addresses_reach_the_portal_as_it_wants_them()
    {
        await Start("portal");
        string file = _dir.File("Žluťoučký kůň.txt"), locked = _dir.File("read only.txt"), folder = _dir.Dir("sub folder");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead);
        Assert.Equal("done", await Harness("open", file));
        Assert.Equal("done", await Harness("open", locked));
        Assert.Equal("done", await Harness("ask", file));
        Assert.Equal("done", await Harness("open", folder));
        Assert.Equal("done", await Harness("show", file));
        Assert.Equal("done", await Harness("address", "https://www.filecat.eu/?q=\u010d"));

        var calls = Calls(6);
        void File_(int index, string method, string path, bool ask, bool writable)
        {
            Assert.Equal(method, calls[index].GetProperty("method").GetString());
            Assert.Equal(path, calls[index].GetProperty("file").GetString());
            var options = calls[index].GetProperty("options");
            Assert.Equal(ask, options.GetProperty("ask").GetBoolean());
            Assert.Equal(writable, options.GetProperty("writable").GetBoolean());
            Assert.True(calls[index].GetProperty("pathOnly").GetBoolean()); // no other program sees the file opened
        }
        File_(0, "OpenFile", file, ask: false, writable: true);
        File_(1, "OpenFile", locked, ask: false, writable: UnixPermissions.CurrentUserId == 0);
        File_(2, "OpenFile", file, ask: true, writable: true);
        File_(3, "OpenFile", folder, ask: false, writable: true);
        Assert.Equal("OpenDirectory", calls[4].GetProperty("method").GetString());
        Assert.Equal(file, calls[4].GetProperty("file").GetString());
        Assert.False(calls[4].GetProperty("pathOnly").GetBoolean());
        Assert.Equal("https://www.filecat.eu/?q=\u010d", calls[5].GetProperty("value").GetString());
    }

    [Fact]
    public async Task Settings_read_as_gsettings_prints_them()
    {
        await Start("portal");
        Assert.Equal("'Yaru-dark'\ndone", await Harness("setting", "org.gnome.desktop.interface", "icon-theme"));
        Assert.Equal("false\ndone", await Harness("setting", "org.gnome.desktop.interface", "enable-animations"));
        Assert.Equal("(not said)\ndone", await Harness("setting", "org.gnome.desktop.interface", "no-such-key"));
    }

    [Fact]
    public async Task Saved_passwords_need_the_portals_key_and_nothing_asks_for_it_unbidden()
    {
        await Start("portal");
        string kept = await Harness("secret", "kept", "read-quietly");
        if (kept.Contains("libsecret is not installed", StringComparison.Ordinal)) Assert.Skip("This system has no libsecret.");
        Assert.Equal("True\nlocked: FileCat's Flatpak cannot tell whether reading a saved password would ask to unlock the desktop keyring.\ndone", kept);
    }

    [Fact]
    public async Task The_computer_stays_awake_until_the_same_request_is_closed()
    {
        await Start("portal");
        using var harness = StartHarness("awake");
        var asked = Calls(1)[0];
        Assert.Equal("Inhibit", asked.GetProperty("method").GetString());
        Assert.Equal("12", asked.GetProperty("value").GetString()); // suspend and idle, not logging out
        Assert.Equal("File operations are running", asked.GetProperty("options").GetProperty("reason").GetString());
        await harness.StandardInput.WriteLineAsync();
        var closed = Calls(2)[1];
        Assert.Equal("Close", closed.GetProperty("method").GetString());
        Assert.Equal("/org/freedesktop/portal/desktop/request/1/2", closed.GetProperty("file").GetString());
        await harness.StandardInput.WriteLineAsync();
        Assert.True(harness.WaitForExit(10_000));
        Assert.Equal(2, _calls.Count); // asking twice asked the desktop once
    }

    [Fact]
    public async Task A_refusal_comes_back_in_the_portals_words()
    {
        await Start("portal");
        string refused = _dir.File("refused.txt");
        Assert.Equal("failed: This file is not for opening.", await Harness("open", refused));
        Assert.Equal("Could not open “refused.txt”: The operation failed. System message: “This file is not for opening.” (IOException).\ndone", await Harness("shell", refused));
        Assert.StartsWith("Could not open “missing.txt”: The operation failed. System message: “No such file", await Harness("shell", Path.Combine(_dir.Path, "missing.txt")));
    }

    [Fact]
    public async Task What_the_portal_says_after_it_took_the_request_comes_back_too()
    {
        await Start("portal");
        string denied = _dir.File("denied.txt");
        // The portal gives no reason. A file in one of the sandbox's own folders has one: no other program sees it.
        string why;
        using (Platform.FlatpakSandbox.Assume(true)) why = Platform.FlatpakSandbox.OwnFolderNote(denied) ?? "The desktop refused the request.";
        Assert.Equal("failed: " + why, await Harness("open", denied));
        Assert.Equal("failed: " + why, await Harness("show", denied));
        Assert.Equal($"Could not open “denied.txt”: {why}\ndone", await Harness("shell", denied));
        Assert.Equal("failed: The desktop refused the request.", await Harness("address", "https://denied.example/"));
        Assert.Equal("done", await Harness("ask", _dir.File("given up.txt"))); // the person closed the desktop's window
        Assert.Equal("failed: The desktop did not answer.", await Harness("open", _dir.File("portal ends.txt")));
    }

    [Fact]
    public async Task A_desktop_without_a_portal_is_named()
    {
        await Start("none");
        Assert.Equal("failed: This desktop has no portal for it (xdg-desktop-portal is missing or too old).", await Harness("open", _dir.File("a.txt")));
        Assert.Equal("(not said)\ndone", await Harness("setting", "org.gnome.desktop.interface", "icon-theme"));
        if (await Harness("secret", "kept") is var kept && !kept.Contains("libsecret is not installed", StringComparison.Ordinal))
            Assert.Equal("False\ndone", kept); // without the portal, passwords last for the session
    }

    private async Task Start(string kind)
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("The desktop's portals are Linux's.");
        if (!File.Exists("/usr/bin/python3") || !File.Exists("/usr/bin/dbus-daemon")) Assert.Skip("This system has no Python or dbus-daemon.");
        var start = new ProcessStartInfo("/usr/bin/python3") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in new[] { "-B", "-c", StandIn, kind }) start.ArgumentList.Add(argument);
        _portal = Process.Start(start)!;
        var errors = _portal.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        _address = await _portal.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken) ?? "";
        if (_address.Length == 0 && await errors is var why && why.Contains("No module named 'gi'", StringComparison.Ordinal))
            Assert.Skip("This system's Python has no GObject bindings (python3-gi).");
        Assert.StartsWith("unix:", _address);
        Assert.Equal("ready", await _portal.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The first <paramref name="count"/> calls the portal got, once they are there.</summary>
    private List<JsonElement> Calls(int count)
    {
        while (_calls.Count < count)
        {
            var line = _portal!.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask();
            Assert.True(line.Wait(TimeSpan.FromSeconds(30)), "The portal got no further call.");
            _calls.Add(JsonDocument.Parse(line.Result!).RootElement);
        }
        return _calls;
    }

    private Process StartHarness(params string[] request)
    {
        var start = new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, "FileCat.CoreCrashHarness"))
        { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("--desktop-portal");
        foreach (string argument in request) start.ArgumentList.Add(argument);
        start.Environment["DBUS_SESSION_BUS_ADDRESS"] = _address;
        return Process.Start(start)!;
    }

    private async Task<string> Harness(params string[] request)
    {
        using var harness = StartHarness(request);
        string output = await harness.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await harness.WaitForExitAsync(TestContext.Current.CancellationToken);
        return output.Trim();
    }
}
