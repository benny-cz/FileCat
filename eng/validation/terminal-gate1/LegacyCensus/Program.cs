// Terminal gate 1 harness: runs FileCat 1.0.0's own process census, from the real 1.0.0 FileCat.dll, as its scanner does.
//
//   legacy-census <1.0.0 payload folder> census            the ordinary census 1.0.0's device scan takes first
//                                                           (SingleInstance.OtherFileCatRunning, with its diagnostics)
//   legacy-census <1.0.0 payload folder> image <file>...    1.0.0's apphost classifier on each file (IsFileCatAppHost)
//   legacy-census <1.0.0 payload folder> decide             RecoveryProcessCensus.Decide over the ordinary census with no
//                                                           administrator census: what 1.0.0 concludes without pkexec
//
// 1.0.0's FileCat assemblies and third-party libraries load from the payload folder; the .NET framework is this harness's.
// Nothing here writes: the census reads /proc, the classifier reads the files given.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: legacy-census <payload> census|decide|image <file>...");
    return 2;
}
string payload = Path.GetFullPath(args[0]);
var context = new LegacyContext(payload);
var app = context.LoadFromAssemblyPath(Path.Combine(payload, "FileCat.dll"));
Console.WriteLine($"legacy FileCat.dll {app.GetName().Version} {app.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
var single = app.GetType("FileCat.App.SingleInstance", throwOnError: true)!;
var flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
var census = single.GetMethod("OtherFileCatRunning", flags,
    [typeof(Func<Process[]>), typeof(Func<Process, bool?>), typeof(int?), typeof(Action<int, string, string>), typeof(bool), typeof(Func<string?>)])
    ?? throw new MissingMethodException("SingleInstance.OtherFileCatRunning(6)");
bool? Ordinary()
{
    Action<int, string, string> diagnostic = (pid, name, reason) => Console.WriteLine($"diagnostic pid={pid} name={name}: {reason}");
    return (bool?)census.Invoke(null, [null, null, null, diagnostic, false, null]);
}
static string Word(bool? result) => result is null ? "unknown" : result.Value ? "running" : "clear";
switch (args[1])
{
    case "census":
    {
        var result = Ordinary();
        Console.WriteLine($"census {Word(result)}");
        return 0;
    }
    case "decide":
    {
        var recovery = app.GetType("FileCat.App.RecoveryProcessCensus", throwOnError: true)!;
        var decide = recovery.GetMethod("Decide", flags) ?? throw new MissingMethodException("RecoveryProcessCensus.Decide");
        var result = (bool?)decide.Invoke(null, [(Func<bool?>)Ordinary, null, false]);
        Console.WriteLine($"decide {Word(result)} (scan {(result == false ? "proceeds" : "refused: other FileCat processes may still write")})");
        return 0;
    }
    case "image":
    {
        var classify = single.GetMethod("IsFileCatAppHost", flags, [typeof(Stream)])
            ?? throw new MissingMethodException("SingleInstance.IsFileCatAppHost(Stream)");
        foreach (string file in args.Skip(2))
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var result = (bool?)classify.Invoke(null, [input]);
            Console.WriteLine($"image {(result is null ? "unknown" : result.Value ? "FileCat" : "other")} {file}");
        }
        return 0;
    }
    default:
        Console.Error.WriteLine("unknown mode " + args[1]);
        return 2;
}

/// <summary>1.0.0's own assemblies from its payload; framework assemblies stay the harness's, so types are shared.</summary>
sealed class LegacyContext(string payload) : AssemblyLoadContext("FileCat 1.0.0", isCollectible: false)
{
    private static readonly HashSet<string> Platform = new(
        ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase);

    protected override Assembly? Load(AssemblyName name)
    {
        string simple = name.Name ?? "";
        if (Platform.Contains(simple)) return null; // the framework (and this harness): shared with the default context
        string candidate = Path.Combine(payload, simple + ".dll");
        return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
    }
}
