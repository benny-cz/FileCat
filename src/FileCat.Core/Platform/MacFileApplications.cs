using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Platform;

[SupportedOSPlatform("macos")]
internal sealed partial class MacFileApplications : UnixFileApplications
{
    [Technical]
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly Lazy<bool> AppKitLoaded = new(() =>
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _));

    protected override (IReadOnlyList<FileApplication>, IReadOnlyList<FileApplication>) FindApplications(string path)
    {
        if (!AppKitLoaded.Value) throw Fault.New<PlatformNotSupportedException>(PlatformMsg.MacOSAppKitFrameworkUnavailableText);
        nint pool = objc_autoreleasePoolPush();
        try
        {
            nint workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
            nint pathString = StringFromUtf8(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
            nint fileUrl = SendObject(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), pathString);
            nint array = SendObject(workspace, sel_registerName("URLsForApplicationsToOpenURL:"), fileUrl);
            string? defaultPath = UrlPath(SendObject(workspace, sel_registerName("URLForApplicationToOpenURL:"), fileUrl));
            nint fileManager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            nuint count = (nuint)Send(array, sel_registerName("count"));
            var paths = new HashSet<string>(StringComparer.Ordinal);
            var apps = new List<FileApplication>();
            for (nuint i = 0; i < count; i++)
            {
                nint url = SendIndex(array, sel_registerName("objectAtIndex:"), i);
                nint appPathString = Send(url, sel_registerName("path"));
                string? appPath = StringValue(appPathString);
                if (appPath is null || !IsApplicationPath(appPath) || !paths.Add(appPath)) continue;
                string? name = StringValue(SendObject(fileManager, sel_registerName("displayNameAtPath:"), appPathString));
                bool isDefault = string.Equals(appPath, defaultPath, StringComparison.Ordinal);
                var app = new FileApplication(appPath, name ?? Path.GetFileNameWithoutExtension(appPath), isDefault);
                if (isDefault) apps.Insert(0, app);
                else apps.Add(app);
            }
            return (apps, []);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    protected override void LaunchApplication(string path, string applicationId)
    {
        if (!IsApplicationPath(applicationId) || !Directory.Exists(applicationId))
            throw Fault.New<IOException>(PlatformMsg.ChooseInstalledMacOSApplicationAppSelectedText);

        // The system tool hands the exact bundle and document to Launch Services. The bundle and document are absolute
        // paths and are passed as separate arguments. Wait for the launch request, rather than for the application.
        var start = new ProcessStartInfo(PortableShellServices.ResolveSystemTool("open"))
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            ArgumentList = { "-a", applicationId, path },
        };
        using var process = Process.Start(start) ?? throw Fault.New<IOException>(PlatformMsg.MacOSCouldNotStartOpenCommandText);
        string error = process.StandardError.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode == 0) return;
        if (error.Length == 0) throw Fault.New<IOException>(PlatformMsg.MacOSCouldNotOpenFileText);
        // l10n: technical (the system tool's own message)
        throw new IOException(error);
    }

    private static bool IsApplicationPath(string path) => Path.IsPathFullyQualified(path) &&
        !PathUtil.HasAmbiguousUnixName(path) && path.EndsWith(".app", StringComparison.OrdinalIgnoreCase);

    private static string? UrlPath(nint url) => StringValue(Send(url, sel_registerName("path")));
    private static string? StringValue(nint value) => Marshal.PtrToStringUTF8(Send(value, sel_registerName("UTF8String")));

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass([Technical] string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName([Technical] string name);
    [LibraryImport(ObjC)] private static partial nint objc_autoreleasePoolPush();
    [LibraryImport(ObjC)] private static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Send(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendObject(nint receiver, nint selector, nint argument);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendIndex(nint receiver, nint selector, nuint index);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)] private static partial nint StringFromUtf8(nint receiver, nint selector, string value);
}
