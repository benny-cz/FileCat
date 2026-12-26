/// <summary>
/// Runs in a process whose <c>DOTNET_STARTUP_HOOKS</c> names this assembly, and writes the names of the assemblies that the
/// process had loaded when it ended. The runtime wants the class outside any namespace. It stands here because the tests' own
/// assembly loads <c>FileCat.Core</c> before anything else (tests/TestHost.cs).
/// </summary>
internal static class StartupHook
{
    public static void Initialize() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        File.WriteAllLines(Environment.GetEnvironmentVariable("FILECAT_LOADED_ASSEMBLIES")!, AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name!));
}
