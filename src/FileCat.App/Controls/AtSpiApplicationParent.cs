using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Avalonia.Threading;

namespace FileCat.App.Controls;

/// <summary>
/// Gives Avalonia 12.1's AT-SPI application object the desktop as its parent. Avalonia's application object reports
/// the null reference, where GTK, Qt and GNOME Shell report the root that the registry named when it embedded them.
/// Orca 51 takes an application whose parent is not the desktop for one "unknown to AT-SPI2" and ignores its windows
/// and events, so with Orca 51 FileCat's focus changes went unspoken (Arch Linux, GNOME 51; Linux stable rehearsal,
/// 18 December 2026). When FileCat's window bridge first meets a server, which is while Avalonia adds the first window
/// and before it asks the registry to embed the application, the application object is registered again with
/// Avalonia's own handlers. Its accessible handler is wrapped so that the parent names the registry's root under the
/// registry's bus name, as GTK reports it. That name is asked of the bus, so until it is known the parent stays
/// Avalonia's; clients that read it before are then told of the change, which libatspi applies to the parent it
/// cached. A server whose application is already embedded is left alone, and a member that is missing or fails leaves
/// Avalonia's own registration, or restores it.
/// </summary>
internal static class AtSpiApplicationParent
{
    internal const string ServerType = "Avalonia.FreeDesktop.AtSpi.AtSpiServer";
    internal const string RootPath = "/org/a11y/atspi/accessible/root";
    internal const string RegistryName = "org.a11y.atspi.Registry";
    private const string AccessibleHandlerType = "Avalonia.FreeDesktop.AtSpi.ApplicationAccessibleHandler";
    private const string ApplicationHandlerType = "Avalonia.FreeDesktop.AtSpi.ApplicationNodeApplicationHandler";
    private const string AccessibleInterface = "IOrgA11yAtspiAccessible";
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly ConditionalWeakTable<object, object> Seen = new();
    private static readonly object Marker = new();
    private static int s_reported;

    internal sealed record Members(
        FieldInfo Connection, FieldInfo AppRoot, FieldInfo Registration, FieldInfo Events, FieldInfo Context,
        FieldInfo Embedded, FieldInfo EmbedTask, FieldInfo EmbedSync, MethodInfo Rebuild,
        ConstructorInfo AccessibleHandler, ConstructorInfo ApplicationHandler, Type Accessible,
        ConstructorInfo Reference, MethodInfo ToStruct, ConstructorInfo Path,
        MethodInfo Register, MethodInfo Call, PropertyInfo Body, MethodInfo PropertyChange, ConstructorInfo Variant);

    /// <summary>The members used, or null when this Avalonia version does not provide them as expected.</summary>
    internal static Members? For(Type serverType)
    {
        if (serverType.FullName != ServerType) return null;
        FieldInfo? Field(string name) => serverType.GetField(name, Instance);
        var connection = Field("_a11yConnection");
        var appRoot = Field("_appRoot");
        var registration = Field("_appRootRegistration");
        var events = Field("_appRootEventHandler");
        var context = Field("_syncContext");
        var embedded = Field("_isEmbedded");
        var embedTask = Field("_embedTask");
        var embedSync = Field("_embedSync");
        var rebuild = serverType.GetMethod("BuildAndRegisterAppRootAsync", Instance, Type.EmptyTypes);
        if (connection is null || appRoot is null || events is null || embedSync is null ||
            registration?.FieldType != typeof(IDisposable) || context?.FieldType != typeof(SynchronizationContext) ||
            embedded?.FieldType != typeof(bool) || embedTask?.FieldType != typeof(Task) || rebuild?.ReturnType != typeof(Task))
            return null;

        var assembly = serverType.Assembly;
        var accessibleHandler = assembly.GetType(AccessibleHandlerType)?.GetConstructor(Instance, [serverType, appRoot.FieldType]);
        var applicationHandler = assembly.GetType(ApplicationHandlerType)?.GetConstructor(Instance, Type.EmptyTypes);
        var accessible = accessibleHandler?.DeclaringType?.GetInterfaces().FirstOrDefault(i => i.Name == AccessibleInterface);
        var referenceType = accessible?.GetProperty("Parent")?.PropertyType;
        var register = Method(connection.FieldType, "RegisterObjects", typeof(Task<IDisposable>), p =>
            p is [_, { ParameterType: var targets }, { ParameterType: var sync }] &&
            targets == typeof(IEnumerable<object>) && sync == typeof(SynchronizationContext));
        var pathType = register?.GetParameters()[0].ParameterType;
        var call = Method(connection.FieldType, "CallMethodAsync", null, p =>
            p is [{ ParameterType: var a }, { ParameterType: var b }, { ParameterType: var c }, { ParameterType: var d }, { ParameterType: var e }, { ParameterType: var f }] &&
            a == typeof(string) && b == pathType && c == typeof(string) && d == typeof(string) && e == typeof(CancellationToken) && f == typeof(object[]));
        var messageType = call?.ReturnType is { IsGenericType: true } returned && returned.GetGenericTypeDefinition() == typeof(Task<>)
            ? returned.GetGenericArguments()[0] : null;
        var body = messageType?.GetProperty("Body", Instance);
        var propertyChange = Method(events.FieldType, "EmitPropertyChangeSignal", typeof(void), p =>
            p is [{ ParameterType: var name }, _] && name == typeof(string));
        var variant = propertyChange?.GetParameters()[1].ParameterType.GetConstructor(Instance, [typeof(object)]);
        var reference = pathType is null ? null : referenceType?.GetConstructor(Instance, [typeof(string), pathType]);
        var toStruct = referenceType?.GetMethod("ToDbusStruct", Instance, Type.EmptyTypes);
        var path = pathType?.GetConstructor(Instance, [typeof(string)]);
        if (accessibleHandler is null || applicationHandler is null || accessible is null || register is null || call is null ||
            body is null || !typeof(IReadOnlyList<object>).IsAssignableFrom(body.PropertyType) || propertyChange is null ||
            variant is null || reference is null || toStruct is null || path is null)
            return null;
        return new Members(connection, appRoot, registration, events, context, embedded, embedTask, embedSync, rebuild,
            accessibleHandler, applicationHandler, accessible, reference, toStruct, path, register, call, body, propertyChange, variant);
    }

    private static MethodInfo? Method(Type type, string name, Type? returns, Func<ParameterInfo[], bool> parameters) =>
        type.GetMethods(Instance).FirstOrDefault(m => m.Name == name && (returns is null || m.ReturnType == returns) && parameters(m.GetParameters()));

    /// <summary>Avalonia's accessible handler for the application object, its parent replaceable.</summary>
    internal static ApplicationParentProxy Wrap(Members members, object handler)
    {
        var proxy = (ApplicationParentProxy)DispatchProxy.Create(members.Accessible, typeof(ApplicationParentProxy));
        proxy.Handler = handler;
        return proxy;
    }

    /// <summary>A reference to the registry's root under the given bus name, as the registry gives it when embedding.</summary>
    internal static object RootReference(Members members, string busName) =>
        members.Reference.Invoke([busName, members.Path.Invoke([RootPath])]);

    /// <summary>Gives the application object of a server its parent, once per server, before the application is embedded.</summary>
    internal static void Apply(object server)
    {
        // The window bridge is also built on stand-ins for the server in tests.
        if (server.GetType().FullName != ServerType || !Seen.TryAdd(server, Marker)) return;
        Members? m = null;
        bool unregistered = false;
        try
        {
            m = For(server.GetType());
            if (m is null)
            {
                Report("the members expected for Avalonia 12.1 were not found");
                return;
            }
            lock (m.EmbedSync.GetValue(server)!)
            {
                if ((bool)m.Embedded.GetValue(server)! || m.EmbedTask.GetValue(server) is not null)
                {
                    Report("the application was embedded before its first window was added");
                    return;
                }
            }
            if (m.Connection.GetValue(server) is not { } connection || m.AppRoot.GetValue(server) is not { } appRoot ||
                m.Registration.GetValue(server) is not IDisposable avalonia || m.Events.GetValue(server) is not { } events)
            {
                Report("the application object was not registered");
                return;
            }
            var context = (SynchronizationContext?)m.Context.GetValue(server);
            var proxy = Wrap(m, m.AccessibleHandler.Invoke([server, appRoot]));
            object[] targets = [proxy, m.ApplicationHandler.Invoke([]), events];
            var root = m.Path.Invoke([RootPath]);
            var bus = m.Path.Invoke(["/org/freedesktop/DBus"]);
            // Each request is queued on the connection before Avalonia's request to embed, so the Id the registry gives
            // and every client's question meet the replacement.
            avalonia.Dispose();
            unregistered = true;
            var registered = (Task<IDisposable>)m.Register.Invoke(connection, [root, targets, context])!;
            m.Registration.SetValue(server, new Registration(registered));
            registered.ContinueWith(t => Restore(m, server, t.Exception?.InnerException?.Message ?? "it was cancelled"),
                CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
            // Asked now, the name usually arrives before any client asks for the parent.
            var owner = CallAsync(m, connection, bus, "GetNameOwner", RegistryName);
            _ = GiveParentAsync(m, connection, bus, proxy, events, registered, owner);
        }
        catch (Exception ex)
        {
            var reason = (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;
            if (unregistered && m is not null) Restore(m, server, reason);
            else Report(reason);
        }
    }

    private static async Task GiveParentAsync(Members members, object connection, object bus, ApplicationParentProxy proxy,
        object events, Task registered, Task<IReadOnlyList<object>> owner)
    {
        try
        {
            // A replacement that failed to register was reported by Restore, and Avalonia's own parent is back.
            try { await registered.ConfigureAwait(false); }
            catch { return; }
            var name = await NameAsync(owner).ConfigureAwait(false);
            if (name is null)
            {
                // The bus starts the registry on its first request, which can be Avalonia's request to embed the
                // application, so FileCat's question can come before the registry has a name.
                await CallAsync(members, connection, bus, "StartServiceByName", RegistryName, 0u).ConfigureAwait(false);
                name = await NameAsync(CallAsync(members, connection, bus, "GetNameOwner", RegistryName)).ConfigureAwait(false);
            }
            if (name is null)
            {
                Report("the bus gave no name for the registry");
                return;
            }
            var reference = RootReference(members, name);
            proxy.DesktopRoot = reference;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    members.PropertyChange.Invoke(events, ["accessible-parent", members.Variant.Invoke([members.ToStruct.Invoke(reference, null)])]);
                }
                catch (Exception ex)
                {
                    Report("the new parent was not announced: " + ((ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message));
                }
            });
            Core.Diagnostics.AppLog.Info("AT-SPI: the application object's parent is the registry's root (" + name + ").");
        }
        catch (Exception ex)
        {
            Report((ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message);
        }
    }

    /// <summary>The registry's bus name from a reply to GetNameOwner, or null when the bus had none.</summary>
    private static async Task<string?> NameAsync(Task<IReadOnlyList<object>> reply)
    {
        try
        {
            return await reply.ConfigureAwait(false) is [string { Length: > 0 } name, ..] ? name : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Calls a method of the bus itself. The request is queued before this returns.</summary>
    private static async Task<IReadOnlyList<object>> CallAsync(Members members, object connection, object bus, string member, params object[] args)
    {
        var call = (Task)members.Call.Invoke(connection, ["org.freedesktop.DBus", bus, "org.freedesktop.DBus", member, CancellationToken.None, args])!;
        await call.ConfigureAwait(false);
        var message = call.GetType().GetProperty("Result")!.GetValue(call);
        return (IReadOnlyList<object>)members.Body.GetValue(message)!;
    }

    /// <summary>Registers Avalonia's own application object again after the replacement failed to register.</summary>
    private static void Restore(Members members, object server, string reason)
    {
        Report("the replacement was not registered, so Avalonia's own application object is registered again: " + reason);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                ((Task)members.Rebuild.Invoke(server, null)!).ContinueWith(
                    t => Core.Diagnostics.AppLog.Warn("Avalonia's AT-SPI application object could not be registered again.", t.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                Core.Diagnostics.AppLog.Warn("Avalonia's AT-SPI application object could not be registered again.", ex);
            }
        });
    }

    private static void Report(string reason)
    {
        if (Interlocked.Exchange(ref s_reported, 1) != 0) return;
        Core.Diagnostics.AppLog.Warn("Screen reader support on Linux: FileCat's application keeps Avalonia's empty parent, " +
            "which Orca 51 and later take for an application outside the desktop: " + reason);
    }

    /// <summary>
    /// Avalonia's handle for the application object while its replacement registers: disposing it removes the
    /// replacement, when it registers if that has not happened yet.
    /// </summary>
    private sealed class Registration(Task<IDisposable> registered) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (registered.IsCompletedSuccessfully) registered.Result.Dispose();
            else registered.ContinueWith(static t => t.Result.Dispose(), CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
    }
}

/// <summary>
/// Avalonia's accessible handler for the application object, answering for it except for the parent once the
/// registry's root is known. DispatchProxy derives the implementing class from this one; it must stay unsealed with
/// a public parameterless constructor.
/// </summary>
internal class ApplicationParentProxy : DispatchProxy
{
    private object? _desktopRoot;

    internal object? Handler { get; set; }

    internal object? DesktopRoot
    {
        get => Volatile.Read(ref _desktopRoot);
        set => Volatile.Write(ref _desktopRoot, value);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == "get_Parent" && DesktopRoot is { } root) return root;
        try
        {
            return targetMethod.Invoke(Handler, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }
}
