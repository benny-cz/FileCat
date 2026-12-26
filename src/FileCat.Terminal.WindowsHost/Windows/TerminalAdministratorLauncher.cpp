// Native, console-subsystem entry for the explicit administrator terminal. UAC can build the elevated environment from
// ordinary-account registry values. Remove every .NET runtime override before starting the managed filecat-tui.exe beside
// this program; no profile, PATH program or command supplied by the caller is executed here.
// Its texts are in eng/localization/messages/FileCat.Native/TerminalAdminWindows.messages.json; the build writes them into
// filecat_text.h.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <string>
#include <vector>
#include <cwchar>
#include "filecat_text.h"

namespace
{
    constexpr DWORD PathLimit = 32768;
    constexpr int Refused = 65;
    constexpr wchar_t InstallKey[] =
        L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{D1370F8A-1070-46C7-8E0C-51EC5729C4B6}_is1";

    // The portable ZIP is deliberately not an elevation entry. A signed copy of this launcher in a writable folder
    // must not be able to start a caller-replaced managed apphost under the publisher's UAC prompt.
    bool TrustedSetupLocation(const std::wstring& self, const std::wstring& folder, const std::wstring& target)
    {
        HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
        if (FAILED(initialized)) return false;
        PWSTR programFiles = nullptr;
        HRESULT found = SHGetKnownFolderPath(FOLDERID_ProgramFiles, KF_FLAG_DEFAULT, nullptr, &programFiles);
        std::wstring expected;
        if (SUCCEEDED(found) && programFiles)
            expected = std::wstring(programFiles) + L"\\FileCat Terminal";
        CoTaskMemFree(programFiles);
        CoUninitialize();
        if (expected.empty() || _wcsicmp(folder.c_str(), expected.c_str()) != 0 ||
            _wcsicmp(self.c_str(), (expected + L"\\filecat-tui-admin.exe").c_str()) != 0)
            return false;

        std::vector<wchar_t> installed(PathLimit);
        DWORD bytes = PathLimit * sizeof(wchar_t);
        DWORD kind = 0;
        if (RegGetValueW(HKEY_LOCAL_MACHINE, InstallKey, L"InstallLocation",
                RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY, &kind, installed.data(), &bytes) != ERROR_SUCCESS ||
            kind != REG_SZ || bytes < 2 * sizeof(wchar_t))
            return false;
        std::wstring recorded(installed.data());
        while (!recorded.empty() && recorded.back() == L'\\') recorded.pop_back();
        if (_wcsicmp(recorded.c_str(), expected.c_str()) != 0) return false;

        DWORD directory = GetFileAttributesW(folder.c_str());
        DWORD launcher = GetFileAttributesW(self.c_str());
        DWORD apphost = GetFileAttributesW(target.c_str());
        return directory != INVALID_FILE_ATTRIBUTES && (directory & FILE_ATTRIBUTE_DIRECTORY) != 0 &&
            (directory & FILE_ATTRIBUTE_REPARSE_POINT) == 0 &&
            launcher != INVALID_FILE_ATTRIBUTES && (launcher & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) == 0 &&
            apphost != INVALID_FILE_ATTRIBUTES && (apphost & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) == 0;
    }

    bool ClearRuntimeEnvironment()
    {
        LPWCH environment = GetEnvironmentStringsW();
        if (!environment) return false;
        std::vector<std::wstring> names;
        for (const wchar_t* entry = environment; *entry; entry += wcslen(entry) + 1)
        {
            const wchar_t* equal = wcschr(entry, L'=');
            if (!equal || equal == entry) continue;
            std::wstring name(entry, equal);
            for (const wchar_t* prefix : { L"DOTNET_", L"COMPLUS_", L"CORECLR_", L"COR_", L"COREHOST_", L"MONO_" })
                if (_wcsnicmp(name.c_str(), prefix, wcslen(prefix)) == 0) { names.push_back(name); break; }
        }
        FreeEnvironmentStringsW(environment);
        for (const auto& name : names)
            if (!SetEnvironmentVariableW(name.c_str(), nullptr)) return false;
    return SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics", L"0") != FALSE &&
        SetEnvironmentVariableW(L"FILECAT_TUI_ELEVATED_BOOTSTRAP", L"1") != FALSE;
    }

    const wchar_t* Arguments(const wchar_t* line)
    {
        bool quoted = false;
        for (; *line && (quoted || (*line != L' ' && *line != L'\t')); ++line)
            if (*line == L'"') quoted = !quoted;
        while (*line == L' ' || *line == L'\t') ++line;
        return line;
    }

    std::wstring Text(fc_message message, const std::vector<const wchar_t*>& values)
    {
        size_t capacity = wcslen(fc_text_w(message)) + 1;
        for (const wchar_t* value : values) capacity += wcslen(value);
        std::wstring text(capacity, L'\0');
        text.resize(fc_format_w(text.data(), capacity, message, values.size(), values.data()));
        return text;
    }

    int Refuse(fc_message reason, const std::vector<const wchar_t*>& values = {})
    {
        const std::wstring text = Text(reason, values);
        fc_language = 0;
        fc_write_error_w(text.c_str(), Text(reason, values).c_str());
        return Refused;
    }
}

int wmain(int argc, wchar_t** argv)
{
    fc_select_language_w(argc, argv, 1);
    if (fc_is_rtl()) fc_language = 0; // A console does not lay out right-to-left text: those languages are English here.
    if (!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32))
        return Refuse(FC_MSG_CouldNotLimitDllLoadingTo);
    std::vector<wchar_t> module(PathLimit), system(PathLimit);
    DWORD count = GetModuleFileNameW(nullptr, module.data(), PathLimit);
    if (!count || count >= PathLimit) return Refuse(FC_MSG_CouldNotIdentifyLauncherFolderNothing);
    std::wstring self(module.data(), count);
    auto split = self.find_last_of(L'\\');
    if (split == std::wstring::npos) return Refuse(FC_MSG_CouldNotIdentifyLauncherFolderNothing);
    std::wstring folder = self.substr(0, split);
    std::wstring target = folder + L"\\filecat-tui.exe";
    if (!TrustedSetupLocation(self, folder, target))
        return Refuse(FC_MSG_AdministratorInspectionNeedsProtectedPerMachine);
    count = GetSystemDirectoryW(system.data(), PathLimit);
    if (!count || count >= PathLimit || !SetCurrentDirectoryW(system.data()))
        return Refuse(FC_MSG_CouldNotUseWindowsSystemFolder);
    if (!ClearRuntimeEnvironment()) return Refuse(FC_MSG_CouldNotClearNetRuntimeEnvironment);

    std::wstring command = L"\"" + target + L"\"";
    const wchar_t* arguments = Arguments(GetCommandLineW());
    if (*arguments) command.append(L" ").append(arguments);
    command.append(L" --elevated");
    std::vector<wchar_t> commandLine(command.begin(), command.end());
    commandLine.push_back(L'\0');
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    // The launcher keeps its console. The managed child inherits no arbitrary handle or caller-chosen working folder.
    if (!CreateProcessW(target.c_str(), commandLine.data(), nullptr, nullptr, FALSE, 0, nullptr,
            system.data(), &startup, &child))
    {
        const std::wstring error = std::to_wstring(GetLastError());
        return Refuse(FC_MSG_CouldNotStartPathWindowsError, { target.c_str(), error.c_str() });
    }
    CloseHandle(child.hThread);
    DWORD waited = WaitForSingleObject(child.hProcess, INFINITE);
    DWORD code = Refused;
    if (waited != WAIT_OBJECT_0 || !GetExitCodeProcess(child.hProcess, &code) || code == STILL_ACTIVE)
        code = Refused;
    CloseHandle(child.hProcess);
    return static_cast<int>(code);
}
