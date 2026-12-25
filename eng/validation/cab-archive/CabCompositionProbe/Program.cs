using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Usage: FileCat.CabCompositionProbe --app <payload>/FileCat.dll --worker <payload>/<worker> <tested commit>
//
// Composes the qualification and the production archive backends of one published application (its payload: the folder
// a package is made from) as its ordinary startup does, and reports the formats with the SHA-256 of the application
// assembly and of the worker. It refuses, with exit code 2 and its reason, unless the report can only describe that payload
// at that commit: the worker is the payload's own (this platform's worker file, in the application's folder), and the
// application assembly and the FileCat.Core it composes with both name the reported commit in their informational
// versions. The release manifest binds the report to the payload it records (--payload) by the two hashes.

if (args.Length != 5 || args[0] != "--app" || args[2] != "--worker")
{
    Console.Error.WriteLine("Usage: FileCat.CabCompositionProbe --app <payload>/FileCat.dll --worker <payload>/<worker> <tested commit>");
    return 2;
}

string appPath = Path.GetFullPath(args[1]);
string workerPath = Path.GetFullPath(args[3]);
string commit = args[4];
string folder = Path.GetDirectoryName(appPath)!;
StringComparison paths = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
// The file each platform's package lanes run as the archive worker: the application itself on Windows and Linux, and on
// macOS the launcher beside it, signed with only the App Sandbox entitlement.
string workerName = OperatingSystem.IsWindows() ? "FileCat.exe" : OperatingSystem.IsMacOS() ? "FileCatArchiveWorker" : "FileCat";
if (!File.Exists(appPath) || !File.Exists(workerPath) || commit.Length != 40 ||
    !commit.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
    return Refuse("The app or worker is missing, or the tested commit is not 40 lowercase hexadecimal digits.");
if (Path.GetFileName(appPath) != "FileCat.dll")
    return Refuse("The app is a payload's FileCat.dll, not " + Path.GetFileName(appPath) + ".");
if (!string.Equals(Path.GetDirectoryName(workerPath), folder, paths) || Path.GetFileName(workerPath) != workerName)
    return Refuse($"The worker is not the payload's own: {workerName} in the folder of the app, {folder}.");

AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string candidate = Path.Combine(folder, name.Name + ".dll");
    return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
};

Assembly app = AssemblyLoadContext.Default.LoadFromAssemblyPath(appPath);
string? appCommit = SourceCommit(app);
if (appCommit != commit)
    return Refuse($"The app was built from {appCommit ?? "an unnamed source"}, not {commit}.");
// The routes composed are FileCat.Core's: it must be the payload's own, from the same commit. It is loaded first, from
// the app's folder, so the composition below binds to it and a Core of another commit is refused before it runs.
string corePath = Path.Combine(folder, "FileCat.Core.dll");
if (!File.Exists(corePath))
    return Refuse("The payload has no FileCat.Core.dll beside the app.");
Assembly core = AssemblyLoadContext.Default.LoadFromAssemblyPath(corePath);
string? coreCommit = SourceCommit(core);
if (coreCommit != commit)
    return Refuse($"The app's FileCat.Core was built from {coreCommit ?? "an unnamed source"}, not {commit}.");
Type services = app.GetType("FileCat.App.Services.AppServices", throwOnError: true)!;
MethodInfo qualification = services.GetMethod("QualificationBackends", BindingFlags.NonPublic | BindingFlags.Static)
    ?? throw new MissingMethodException("QualificationBackends");
MethodInfo production = services.GetMethod("ProductionArchiveBackends", BindingFlags.NonPublic | BindingFlags.Static)
    ?? throw new MissingMethodException("ProductionArchiveBackends");
object qualifiedBackends = qualification.Invoke(null, [workerPath])
    ?? throw new InvalidOperationException("The qualification backend set is absent.");
object productionBackends = production.Invoke(null, null)
    ?? throw new InvalidOperationException("The production backend set is absent.");

if (AppDomain.CurrentDomain.GetAssemblies().Where(assembly => assembly.GetName().Name == "FileCat.Core").ToArray() is not [var composed] ||
    composed != core)
    return Refuse("The composition did not use the payload's FileCat.Core alone.");

string[] qualificationFormats = Formats(qualifiedBackends);
string[] productionFormats = Formats(productionBackends);
string[] expectedQualification = ["Bzip2", "Cab", "Gzip", "Rar5", "SevenZip", "Tar", "TarBzip2",
    "TarGzip", "TarZstd", "Zstd"];
// WP-X4 lists CAB on the three qualified runtimes: ordinary startup composes it beside the ten formats.
string[] expectedProduction = ["Bzip2", "Cab", "Gzip", "Rar5", "SevenZip", "Tar", "TarBzip2",
    "TarGzip", "TarZstd", "Zip", "Zstd"];
if (!qualificationFormats.SequenceEqual(expectedQualification) ||
    !productionFormats.SequenceEqual(expectedProduction))
    return Refuse("The CAB qualification or production composition changed: " + string.Join(", ", qualificationFormats) +
        "; " + string.Join(", ", productionFormats) + ".");

Console.WriteLine(JsonSerializer.Serialize(new
{
    schema = "filecat-cab-composition-probe/1",
    rid = RuntimeInformation.RuntimeIdentifier,
    testedCommit = commit,
    appAssemblySha256 = Sha(appPath),
    workerSha256 = Sha(workerPath),
    qualificationFormats,
    productionFormats,
    result = "passed",
}, new JsonSerializerOptions { WriteIndented = true }));
return 0;

static int Refuse(string reason)
{
    Console.Error.WriteLine("Composition probe refused: " + reason);
    return 2;
}

// The commit an assembly's informational version names ("1.0.0+<40 hex>"), as the release manifest reads it, or null.
static string? SourceCommit(Assembly assembly)
{
    string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    int plus = informational?.LastIndexOf('+') ?? -1;
    string? named = plus < 0 ? null : informational![(plus + 1)..];
    return named is { Length: 40 } && named.All(Uri.IsHexDigit) ? named.ToLowerInvariant() : null;
}

static string[] Formats(object backends)
{
    FieldInfo field = backends.GetType().GetField("backends", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingFieldException("ArchiveJobBackends.backends");
    if (field.GetValue(backends) is not IDictionary dictionary)
        throw new InvalidOperationException("The backend dictionary is unavailable.");
    return dictionary.Keys.Cast<object>().Select(key => key.ToString()!)
        .OrderBy(value => value, StringComparer.Ordinal).ToArray();
}

static string Sha(string path)
{
    using FileStream stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}
