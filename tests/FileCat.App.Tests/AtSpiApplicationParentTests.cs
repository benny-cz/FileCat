using System.Reflection;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FileCat.App.Controls;

namespace FileCat.App.Tests;

/// <summary>
/// Avalonia 12.1's AT-SPI application object reported no parent, and Orca 51 ignores an application whose parent is
/// not the desktop, so it presented no focus change in FileCat on Arch Linux (GNOME 51; Linux stable rehearsal,
/// 18 December 2026). FileCat registers the application object again with the registry's root as its parent.
/// </summary>
public sealed class AtSpiApplicationParentTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static Type ServerType => Type.GetType(AtSpiApplicationParent.ServerType + ", Avalonia.FreeDesktop.AtSpi", throwOnError: true)!;

    [Fact]
    public void Avalonia_still_provides_the_members_used_to_give_the_application_its_parent()
    {
        Assert.NotNull(AtSpiApplicationParent.For(ServerType));
        Assert.Null(AtSpiApplicationParent.For(typeof(object)));
    }

    [Fact]
    public async Task The_application_object_answers_as_Avalonia_s_except_for_its_parent_once_the_registry_root_is_known()
    {
        var m = Assert.IsType<AtSpiApplicationParent.Members>(AtSpiApplicationParent.For(ServerType));
        var server = Activator.CreateInstance(ServerType, nonPublic: true)!;
        var appRoot = Activator.CreateInstance(m.AppRoot.FieldType, Any, null, ["FileCat"], null)!;
        var proxy = AtSpiApplicationParent.Wrap(m, m.AccessibleHandler.Invoke([server, appRoot]));
        Assert.True(m.Accessible.IsInstanceOfType(proxy));
        var parent = m.Accessible.GetProperty("Parent")!;

        // Until the registry's bus name is known the parent stays Avalonia's, the null reference.
        Assert.Equal((string.Empty, "/org/a11y/atspi/null"), Describe(parent.GetValue(proxy)!));
        proxy.DesktopRoot = AtSpiApplicationParent.RootReference(m, ":1.2");
        Assert.Equal((":1.2", AtSpiApplicationParent.RootPath), Describe(parent.GetValue(proxy)!));

        // Everything else is Avalonia's own answer.
        Assert.Equal("FileCat", m.Accessible.GetProperty("Name")!.GetValue(proxy));
        Assert.Equal(75u, await (ValueTask<uint>)m.Accessible.GetMethod("GetRoleAsync")!.Invoke(proxy, null)!);
        Assert.Equal(["org.a11y.atspi.Accessible", "org.a11y.atspi.Application"],
            await (ValueTask<List<string>>)m.Accessible.GetMethod("GetInterfacesAsync")!.Invoke(proxy, null)!);

        // The change is announced with the reference as a (so) structure, as Avalonia announces window children.
        var variant = m.Variant.Invoke([m.ToStruct.Invoke(proxy.DesktopRoot, null)]);
        var signature = variant.GetType().GetProperty("Signature")!.GetValue(variant)!;
        Assert.Equal("(so)", signature.GetType().GetProperty("Value")!.GetValue(signature));
    }

    [Fact]
    public void Stand_ins_for_the_server_are_left_alone()
    {
        AtSpiApplicationParent.Apply(new object());
        var server = Activator.CreateInstance(ServerType, nonPublic: true)!;
        // A server that has not started has no application object to register again.
        AtSpiApplicationParent.Apply(server);
        Assert.Null(ServerType.GetField("_appRootRegistration", Any)!.GetValue(server));
    }

    [AvaloniaFact]
    public async Task On_Linux_the_application_object_reports_the_registry_root_as_its_parent_and_is_still_embedded()
    {
        if (!OperatingSystem.IsLinux()) { Assert.Skip("AT-SPI is Linux's."); return; }
        if (Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS") is not { Length: > 0 }) { Assert.Skip("No session bus."); return; }
        var m = Assert.IsType<AtSpiApplicationParent.Members>(AtSpiApplicationParent.For(ServerType));
        var server = Activator.CreateInstance(ServerType, nonPublic: true)!;
        try
        {
            await (Task)ServerType.GetMethod("StartAsync")!.Invoke(server, null)!;
        }
        catch (Exception ex)
        {
            Assert.Skip("No accessibility bus: " + (ex.InnerException ?? ex).Message);
            return;
        }
        var window = new RootWindow { Width = 300, Height = 200, Content = new Button { Content = "Copy" } };
        window.Show();
        try
        {
            var connection = m.Connection.GetValue(server)!;
            var unique = (string)ServerType.GetField("_uniqueName", Any)!.GetValue(server)!;

            // Avalonia builds the window's node while it adds the window, which builds FileCat's bridge.
            ServerType.GetMethod("AddWindow")!.Invoke(server, [ControlAutomationPeer.CreatePeerForElement(window)]);

            bool embedded = false;
            for (int i = 0; i < 100 && !embedded; i++)
            {
                await Task.Delay(50);
                // Avalonia's request to embed the application starts the registry if nothing has yet.
                if ((bool)m.Embedded.GetValue(server)!)
                {
                    var children = (IEnumerable<object>)(await Call(m, connection, AtSpiApplicationParent.RegistryName,
                        AtSpiApplicationParent.RootPath, "org.a11y.atspi.Accessible", "GetChildren"))[0];
                    embedded = children.Cast<IReadOnlyList<object>>().Any(child => (string)child[0] == unique);
                }
            }
            Assert.True(embedded, "The registry does not list the application.");
            var registry = (string)(await Call(m, connection, "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                "GetNameOwner", AtSpiApplicationParent.RegistryName))[0];
            (string, string) reported = default;
            for (int i = 0; i < 100 && reported.Item1 != registry; i++)
            {
                var fields = (IReadOnlyList<object>)await Get(m, connection, unique, "org.a11y.atspi.Accessible", "Parent");
                reported = ((string)fields[0], fields[1].ToString()!);
                if (reported.Item1 != registry) await Task.Delay(50);
            }
            Assert.Equal((registry, AtSpiApplicationParent.RootPath), reported);
            // The application interface is still answered, with the Id the registry gave when it embedded the application.
            Assert.Equal("Avalonia", await Get(m, connection, unique, "org.a11y.atspi.Application", "ToolkitName"));
            Assert.IsType<int>(await Get(m, connection, unique, "org.a11y.atspi.Application", "Id"));
        }
        finally
        {
            window.Close();
            await (ValueTask)ServerType.GetMethod("DisposeAsync")!.Invoke(server, null)!;
        }
    }

    private static (string Service, string Path) Describe(object reference) =>
        ((string)reference.GetType().GetProperty("Service")!.GetValue(reference)!, reference.GetType().GetProperty("Path")!.GetValue(reference)!.ToString()!);

    private static async Task<object> Get(AtSpiApplicationParent.Members m, object connection, string destination, string iface, string property)
    {
        var variant = (await Call(m, connection, destination, AtSpiApplicationParent.RootPath, "org.freedesktop.DBus.Properties", "Get", iface, property))[0];
        return variant.GetType().GetProperty("Value")!.GetValue(variant)!;
    }

    private static async Task<IReadOnlyList<object>> Call(AtSpiApplicationParent.Members m, object connection, string destination, string path,
        string iface, string member, params object[] args)
    {
        var task = (Task)m.Call.Invoke(connection, [destination, m.Path.Invoke([path]), iface, member, CancellationToken.None, args])!;
        await task;
        var message = task.GetType().GetProperty("Result")!.GetValue(task);
        return (IReadOnlyList<object>)m.Body.GetValue(message)!;
    }

    private sealed class RootWindow : Window
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new DescendantFocusWindowAutomationPeer(this);
    }
}
