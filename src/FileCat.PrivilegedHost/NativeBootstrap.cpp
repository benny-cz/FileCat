// The managed helper's checks run after CLR initialization. Establish its loader boundary first.
// Its texts are in eng/localization/messages/FileCat.Native/HelperBootstrap.messages.json; the build writes them into
// filecat_text.h.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <shellapi.h>
#include <aclapi.h>
#include <sddl.h>
#include <string>
#include <vector>
#include <cwchar>
#include <algorithm>
#include "filecat_text.h"

namespace
{
    using RunHost = int (__cdecl *)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);
    constexpr DWORD PathLimit = 32768;

    std::wstring FinalPath(const std::wstring& path)
    {
        HANDLE file = CreateFileW(path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
        if (file == INVALID_HANDLE_VALUE) return {};
        std::vector<wchar_t> buffer(PathLimit);
        DWORD count = GetFinalPathNameByHandleW(file, buffer.data(), PathLimit, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
        CloseHandle(file);
        if (!count || count >= PathLimit) return {};
        std::wstring result(buffer.data(), count);
        if (result.rfind(L"\\\\?\\UNC\\", 0) == 0) return {};
        if (result.rfind(L"\\\\?\\", 0) == 0) result.erase(0, 4);
        return result;
    }

    std::wstring KnownFolder(REFKNOWNFOLDERID id)
    {
        PWSTR folder = nullptr;
        if (FAILED(SHGetKnownFolderPath(id, KF_FLAG_DEFAULT, nullptr, &folder))) return {};
        std::wstring result = FinalPath(folder);
        CoTaskMemFree(folder);
        return result;
    }

    bool TrustedWriter(PSID sid)
    {
        PWSTR text = nullptr;
        if (!sid || !ConvertSidToStringSidW(sid, &text)) return false;
        bool trusted = wcscmp(text, L"S-1-5-18") == 0 || wcscmp(text, L"S-1-5-32-544") == 0 ||
            wcscmp(text, L"S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464") == 0;
        LocalFree(text);
        return trusted;
    }

    bool AdministratorOwnedReadOnlyForUsers(const std::wstring& path)
    {
        HANDLE file = CreateFileW(path.c_str(), READ_CONTROL, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr);
        if (file == INVALID_HANDLE_VALUE) return false;
        PSID owner = nullptr;
        PACL acl = nullptr;
        PSECURITY_DESCRIPTOR descriptor = nullptr;
        DWORD error = GetSecurityInfo(file, SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION,
            &owner, nullptr, &acl, nullptr, &descriptor);
        CloseHandle(file);
        bool trusted = error == ERROR_SUCCESS && acl && TrustedWriter(owner);
        constexpr DWORD write = GENERIC_ALL | GENERIC_WRITE | WRITE_DAC | WRITE_OWNER | DELETE |
            FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES | FILE_DELETE_CHILD;
        if (trusted)
            for (DWORD i = 0; i < acl->AceCount; ++i)
            {
                void* value = nullptr;
                if (!GetAce(acl, i, &value)) { trusted = false; break; }
                auto header = static_cast<ACE_HEADER*>(value);
                if (header->AceFlags & INHERIT_ONLY_ACE) continue;
                if (header->AceType == ACCESS_DENIED_ACE_TYPE || header->AceType == ACCESS_DENIED_OBJECT_ACE_TYPE ||
                    header->AceType == ACCESS_DENIED_CALLBACK_ACE_TYPE || header->AceType == ACCESS_DENIED_CALLBACK_OBJECT_ACE_TYPE) continue;
                // Conditional/object grants need a different access evaluation. Refuse rather than assume trust.
                if (header->AceType != ACCESS_ALLOWED_ACE_TYPE) { trusted = false; break; }
                auto allow = static_cast<ACCESS_ALLOWED_ACE*>(value);
                if ((allow->Mask & write) && !TrustedWriter(&allow->SidStart)) { trusted = false; break; }
            }
        if (descriptor) LocalFree(descriptor);
        return trusted;
    }

    bool Protected(const std::wstring& path, const std::wstring& root)
    {
        auto final = FinalPath(path);
        static const auto x86 = KnownFolder(FOLDERID_ProgramFilesX86);
        for (const auto& folder : { root, x86 })
            if (!folder.empty() && final.size() > folder.size() && final[folder.size()] == L'\\' &&
                _wcsnicmp(final.c_str(), folder.c_str(), folder.size()) == 0)
            {
                // A writable parent can replace an otherwise read-only child; check the entire resolved chain.
                auto node = final;
                while (node.size() >= folder.size())
                {
                    if (!AdministratorOwnedReadOnlyForUsers(node)) return false;
                    if (node.size() == folder.size()) return true;
                    auto slash = node.find_last_of(L'\\');
                    if (slash == std::wstring::npos || slash < folder.size()) return false;
                    node.resize(slash);
                }
            }
        return false;
    }

    bool ProtectedTreeTrusted(const std::wstring& directory, const std::wstring& root,
        DWORD& entries, unsigned depth, ULONGLONG deadline)
    {
        if (depth > 32 || GetTickCount64() > deadline || !Protected(directory + L"\\.", root)) return false;
        WIN32_FIND_DATAW entry{};
        HANDLE search = FindFirstFileW((directory + L"\\*").c_str(), &entry);
        if (search == INVALID_HANDLE_VALUE) return false;
        bool trusted = true;
        do
        {
            if (wcscmp(entry.cFileName, L".") == 0 || wcscmp(entry.cFileName, L"..") == 0) continue;
            if (++entries > 10000 || GetTickCount64() > deadline || (entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) { trusted = false; break; }
            auto child = directory + L"\\" + entry.cFileName;
            if (!Protected(child, root) || ((entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) &&
                !ProtectedTreeTrusted(child, root, entries, depth + 1, deadline))) { trusted = false; break; }
        } while (FindNextFileW(search, &entry));
        DWORD error = GetLastError();
        FindClose(search);
        return trusted && error == ERROR_NO_MORE_FILES;
    }

    bool ClearRuntimeEnvironment()
    {
        // Snapshot names before deleting them. Never change machine/user environment or log its values.
        LPWCH environment = GetEnvironmentStringsW();
        if (!environment) return false;
        std::vector<std::wstring> names;
        for (const wchar_t* entry = environment; *entry; entry += wcslen(entry) + 1)
        {
            const wchar_t* equal = wcschr(entry, L'=');
            if (!equal || equal == entry) continue; // Windows' hidden drive-current-directory entries.
            std::wstring name(entry, equal);
            for (const wchar_t* prefix : { L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COR_", L"COREHOST_", L"MONO_" })
                if (_wcsnicmp(name.c_str(), prefix, wcslen(prefix)) == 0) { names.push_back(name); break; }
        }
        FreeEnvironmentStringsW(environment);
        for (const auto& name : names)
            if (!SetEnvironmentVariableW(name.c_str(), nullptr)) return false;
        // Disable diagnostic attachment as well as startup profiling in this process.
        return SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics", L"0") != FALSE;
    }

    struct Version { unsigned major = 0, minor = 0, patch = 0; };
    bool StableVersion(const wchar_t* text, Version& version)
    {
        for (unsigned* part : { &version.major, &version.minor, &version.patch })
        {
            if (*text < L'0' || *text > L'9') return false;
            unsigned value = 0;
            while (*text >= L'0' && *text <= L'9')
            {
                unsigned digit = *text++ - L'0';
                if (value > (UINT_MAX - digit) / 10) return false;
                value = value * 10 + digit;
            }
            *part = value;
            if (part != &version.patch && *text++ != L'.') return false;
        }
        return *text == 0 && version.major >= 10;
    }
    bool Later(const Version& left, const Version& right)
    {
        if (left.major != right.major) return left.major > right.major;
        if (left.minor != right.minor) return left.minor > right.minor;
        return left.patch > right.patch;
    }

    std::wstring InstalledHost(const std::wstring& root, const std::wstring& programFiles)
    {
        // FDD servicing remains in the administrator-protected .NET installation. No environment/user root.
        auto base = root + L"\\host\\fxr\\";
        WIN32_FIND_DATAW entry{};
        HANDLE search = FindFirstFileW((base + L"*").c_str(), &entry);
        if (search == INVALID_HANDLE_VALUE) return {};
        Version best{};
        std::wstring selected;
        do
        {
            Version version{};
            if (!(entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || !StableVersion(entry.cFileName, version)) continue;
            auto path = base + entry.cFileName + L"\\hostfxr.dll";
            if (Later(version, best) && Protected(path, programFiles)) { best = version; selected = path; }
        } while (FindNextFileW(search, &entry));
        FindClose(search);
        return selected;
    }

    // The arguments as the .NET host takes them, released on every way out.
    struct CommandLine
    {
        int count = 0;
        LPWSTR* values = CommandLineToArgvW(GetCommandLineW(), &count);
        CommandLine() = default;
        CommandLine(const CommandLine&) = delete;
        CommandLine& operator=(const CommandLine&) = delete;
        ~CommandLine() { if (values) LocalFree(values); }
    };

    int Refuse(fc_message reason)
    {
        const UINT style = MB_OK | MB_ICONERROR | MB_TOPMOST | (fc_is_rtl() ? MB_RTLREADING | MB_RIGHT : 0);
#ifdef FILECAT_TEXT_TEST // The tests of the texts read what the window would show.
        wchar_t flags[16];
        swprintf_s(flags, L"%X\t", style);
        const std::wstring shown = flags + std::wstring(fc_text_w(reason));
        fc_write_error_w(shown.c_str(), shown.c_str());
#else
        MessageBoxW(nullptr, fc_text_w(reason), fc_text_w(FC_MSG_FileCatAdministratorHelper), style);
#endif
        return 2;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    // FileCat names the language behind the plan and its digest. Without readable arguments the refusals are English.
    const CommandLine arguments;
    fc_select_language_w(arguments.count, arguments.values, 5);
    try
    {
        std::vector<wchar_t> module(PathLimit), system(PathLimit);
        DWORD count = GetModuleFileNameW(nullptr, module.data(), PathLimit);
        if (!count || count >= PathLimit) return 2;
        auto self = FinalPath(std::wstring(module.data(), count));
        auto root = KnownFolder(FOLDERID_ProgramFiles);
        if (!Protected(self, root)) return Refuse(FC_MSG_AdministratorHelperRunsOnlyFromInstalled);
        auto split = self.find_last_of(L'\\');
        if (split == std::wstring::npos) return 2;
        auto directory = self.substr(0, split);
        auto app = directory + L"\\FileCat.PrivilegedHost.dll";
        DWORD entries = 0;
        if (!ProtectedTreeTrusted(directory, root, entries, 0, GetTickCount64() + 5000))
            return Refuse(FC_MSG_AdministratorHelpersProgramFilesCanChanged);
        for (const auto& name : { L"FileCat.PrivilegedHost.dll", L"FileCat.PrivilegedHost.deps.json", L"FileCat.PrivilegedHost.runtimeconfig.json" })
            if (!Protected(directory + L"\\" + name, root)) return Refuse(FC_MSG_AdministratorHelpersApplicationFilesMissing);
        count = GetSystemDirectoryW(system.data(), PathLimit);
        if (!count || count >= PathLimit || !SetCurrentDirectoryW(system.data()) || !SetDllDirectoryW(L"") ||
            !SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32) ||
            !SetEnvironmentVariableW(L"PATH", system.data()) || !ClearRuntimeEnvironment())
            return Refuse(FC_MSG_AdministratorHelperCouldNotEstablishSafe);

        std::wstring dotnetRoot = directory;
        auto host = directory + L"\\hostfxr.dll";
        if (GetFileAttributesW(host.c_str()) == INVALID_FILE_ATTRIBUTES)
        {
            dotnetRoot = root + L"\\dotnet";
#if defined(_M_X64)
            SYSTEM_INFO native{}; GetNativeSystemInfo(&native);
            if (native.wProcessorArchitecture == PROCESSOR_ARCHITECTURE_ARM64) dotnetRoot += L"\\x64";
#endif
            host = InstalledHost(dotnetRoot, root);
            // hostfxr selects CoreCLR/managed framework files from shared after it loads. Check them first.
            DWORD sharedEntries = 0;
            if (!ProtectedTreeTrusted(dotnetRoot + L"\\shared", root, sharedEntries, 0, GetTickCount64() + 5000))
                return Refuse(FC_MSG_AdministratorHelpersInstalledNetRuntimeCan);
        }
        if (host.empty() || !Protected(host, root)) return Refuse(FC_MSG_AdministratorHelperNeedsProtectedNet10);
        HMODULE library = LoadLibraryExW(host.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!library) return Refuse(FC_MSG_AdministratorHelperCouldNotLoadIts);
        auto run = reinterpret_cast<RunHost>(GetProcAddress(library, "hostfxr_main_startupinfo"));
        if (!run) return Refuse(FC_MSG_AdministratorHelpersNetHostDoesNot);
        if (!arguments.values) return 2;
        // CoreCLR owns process-wide state after initialization; do not unload its host.
        return run(arguments.count, const_cast<const wchar_t**>(arguments.values), self.c_str(), dotnetRoot.c_str(), app.c_str());
    }
    catch (...) { return 2; }
}
