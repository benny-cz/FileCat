using FileCat.Core.State;

if (!OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("The paired-process census probe runs only on Linux.");
    return 2;
}

using var guard = MachineLaunchGuard.OpenInstalled();
bool? legacy = LinuxLegacyProcessCensus.LegacyFileCatRunning(guard,
    (pid, name, result) => Console.WriteLine($"pid={pid} name={name} result={result}"));
Console.WriteLine($"legacy={legacy?.ToString() ?? "unknown"}");
return legacy == false ? 0 : 1;
