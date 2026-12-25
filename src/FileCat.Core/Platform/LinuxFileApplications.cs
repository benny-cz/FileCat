using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Platform;

[SupportedOSPlatform("linux")]
internal sealed partial class LinuxFileApplications : UnixFileApplications
{
    [Technical]
    private const string Gio = "libgio-2.0.so.0", Glib = "libglib-2.0.so.0", GObject = "libgobject-2.0.so.0";

    protected override (IReadOnlyList<FileApplication>, IReadOnlyList<FileApplication>) FindApplications(string path)
    {
        try
        {
            string? type = ContentType(path);
            var known = new HashSet<string>(StringComparer.Ordinal);
            var recommended = new List<FileApplication>();
            if (type is not null)
            {
                nint defaultApp = g_app_info_get_default_for_type(type, 0);
                try
                {
                    if (ReadApp(defaultApp) is { } app)
                    {
                        known.Add(app.Id);
                        recommended.Add(app with { IsDefault = true });
                    }
                }
                finally { Unref(defaultApp); }

                recommended.AddRange(ReadApps(g_app_info_get_all_for_type(type), known, installedOnly: false));
            }
            var other = ReadApps(g_app_info_get_all(), known, installedOnly: true);
            other.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return (recommended, other);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw Fault.New<PlatformNotSupportedException>(PlatformMsg.GLibGioDesktopLibraryRequiredToText, ex);
        }
    }

    private static string? ContentType(string path)
    {
        nint file = g_file_new_for_path(path);
        try
        {
            nint info = g_file_query_info(file, "standard::content-type", 0, 0, out nint error);
            try
            {
                if (info == 0) throw Refusal(error, PlatformMsg.FileTypeCouldNotDeterminedText);
                return Marshal.PtrToStringUTF8(g_file_info_get_content_type(info));
            }
            finally
            {
                Unref(info);
                if (error != 0) g_error_free(error);
            }
        }
        finally { Unref(file); }
    }

    private static List<FileApplication> ReadApps(nint list, HashSet<string> known, bool installedOnly)
    {
        var result = new List<FileApplication>();
        try
        {
            for (nint node = list; node != 0;)
            {
                var entry = Marshal.PtrToStructure<GList>(node);
                node = entry.Next;
                if (installedOnly && g_app_info_should_show(entry.Data) == 0) continue;
                if (ReadApp(entry.Data) is { } app && known.Add(app.Id)) result.Add(app);
            }
        }
        finally
        {
            for (nint node = list; node != 0;)
            {
                var entry = Marshal.PtrToStructure<GList>(node);
                Unref(entry.Data);
                node = entry.Next;
            }
            g_list_free(list);
        }
        return result;
    }

    private static FileApplication? ReadApp(nint app)
    {
        if (app == 0 || !AcceptsFile(app)) return null;
        string? id = Marshal.PtrToStringUTF8(g_app_info_get_id(app));
        string? name = Marshal.PtrToStringUTF8(g_app_info_get_display_name(app));
        return string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) ? null : new FileApplication(id, name);
    }

    private static bool AcceptsFile(nint app) => g_app_info_supports_files(app) != 0 || g_app_info_supports_uris(app) != 0;

    protected override void LaunchApplication(string path, string applicationId)
    {
        nint app = g_desktop_app_info_new(applicationId);
        try
        {
            if (app == 0 || !AcceptsFile(app)) throw Fault.New<IOException>(PlatformMsg.SelectedApplicationNoLongerAvailableFilesText);
            nint file = g_file_new_for_path(path);
            nint list = g_list_prepend(0, file);
            try
            {
                int launched = g_app_info_launch(app, list, 0, out nint error);
                try
                {
                    if (launched == 0) throw Refusal(error, PlatformMsg.DesktopCouldNotOpenFileThatText);
                }
                finally { if (error != 0) g_error_free(error); }
            }
            finally
            {
                g_list_free(list);
                Unref(file);
            }
        }
        finally { Unref(app); }
    }

    /// <summary>What GLib says, or FileCat's own sentence where it says nothing.</summary>
    private static IOException Refusal(nint error, LocalizedText otherwise)
    {
        string? said = error == 0 ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message);
        // l10n: technical (GLib's own message)
        return said is null ? Fault.New<IOException>(otherwise) : new IOException(said);
    }

    private static void Unref(nint instance)
    {
        if (instance != 0) g_object_unref(instance);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GList { public readonly nint Data, Next, Previous; }
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GError { public readonly uint Domain; public readonly int Code; public readonly nint Message; }

    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_file_new_for_path(string path);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_file_query_info(nint file, [Technical] string attributes, int flags, nint cancellable, out nint error);
    [LibraryImport(Gio)] private static partial nint g_file_info_get_content_type(nint info);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_app_info_get_default_for_type(string type, int mustSupportUris);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_app_info_get_all_for_type(string type);
    [LibraryImport(Gio)] private static partial nint g_app_info_get_all();
    [LibraryImport(Gio)] private static partial nint g_app_info_get_id(nint app);
    [LibraryImport(Gio)] private static partial nint g_app_info_get_display_name(nint app);
    [LibraryImport(Gio)] private static partial int g_app_info_should_show(nint app);
    [LibraryImport(Gio)] private static partial int g_app_info_supports_files(nint app);
    [LibraryImport(Gio)] private static partial int g_app_info_supports_uris(nint app);
    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)] private static partial nint g_desktop_app_info_new(string desktopId);
    [LibraryImport(Gio)] private static partial int g_app_info_launch(nint app, nint files, nint launchContext, out nint error);
    [LibraryImport(GObject)] private static partial void g_object_unref(nint instance);
    [LibraryImport(Glib)] private static partial nint g_list_prepend(nint list, nint data);
    [LibraryImport(Glib)] private static partial void g_list_free(nint list);
    [LibraryImport(Glib)] private static partial void g_error_free(nint error);
}
