// The administrator window launcher, FileCat.AdminLauncher.exe (release issue I644). AdministratorWindow starts this
// program, not FileCat.exe, with the shell's runas verb. UAC builds an elevated program's environment from the account's
// registry environment, which the ordinary account changes without elevation, and the .NET runtime takes its profiler,
// startup hook, host and diagnostics settings from the environment before any of FileCat's code runs. So the launcher
// removes those settings, as the administrator helper's native bootstrap does (I155), and only then starts the
// FileCat.exe beside it, with exactly the arguments it was given and the system folder as its working folder. It starts
// nothing else and takes no program from its arguments. It stays until that FileCat exits and returns its exit code, and
// becomes idle only after FileCat has, so the ordinary window follows the new window's startup and lifetime through this
// process as it followed FileCat.exe before.
//
// Setup has one other request, "--check-files" with a folder and nothing else: see CheckFiles below. It starts nothing.
//
// Its texts are in eng/localization/messages/FileCat.Native/AdminLauncher.messages.json; the build writes them into
// filecat_text.h. The language is the first argument of FileCat, --ui-language, which the new FileCat reads as well.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <atomic>
#include <string>
#include <vector>
#include <cstdlib>
#include <cwchar>
#include "filecat_text.h"

namespace
{
    constexpr DWORD PathLimit = 32768;
    constexpr int Refused = 2;
    constexpr int SomeFilesNotChecked = 1;
    constexpr DWORD CheckLimitMs = 120000;
    constexpr int CheckThreads = 16;

    // The runtime's own settings: the prefixes the helper's bootstrap removes, compared without case as Windows compares
    // environment names. The machine and account environments stay as they are; nothing here reads or logs a value.
    bool ClearRuntimeEnvironment()
    {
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
        // No debugger, profiler or diagnostic port can attach to the administrator window later either.
        return SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics", L"0") != FALSE;
    }

    // The arguments exactly as this program received them: its command line after the program name. The program name
    // ends at the first space or tab outside quotes, as the C runtime reads it, and so FileCat.exe's .NET host reads
    // the rest of the same text into the same arguments.
    const wchar_t* Arguments(const wchar_t* line)
    {
        bool quoted = false;
        for (; *line && (quoted || (*line != L' ' && *line != L'\t')); ++line)
            if (*line == L'"') quoted = !quoted;
        while (*line == L' ' || *line == L'\t') ++line;
        return line;
    }

    int Refuse(const wchar_t* reason)
    {
        const UINT style = MB_OK | MB_ICONERROR | MB_TOPMOST | (fc_is_rtl() ? MB_RTLREADING | MB_RIGHT : 0);
#ifdef FILECAT_TEXT_TEST // The tests of the texts read what the window would show.
        wchar_t flags[16];
        swprintf_s(flags, L"%X\t", style);
        const std::wstring shown = flags + std::wstring(reason);
        fc_write_error_w(shown.c_str(), shown.c_str());
#else
        MessageBoxW(nullptr, reason, fc_text_w(FC_MSG_FileCatAdministratorWindow), style);
#endif
        return Refused;
    }

    int Refuse(fc_message reason) { return Refuse(fc_text_w(reason)); }

    // The ordinary window waits for this process to become idle before it removes a request it staged for the new
    // window, and the new FileCat reads that request before it shows anything. So wait until FileCat is idle, has
    // exited, or turns out to have no message queue to wait for.
    void WaitForStartup(HANDLE process)
    {
        while (WaitForInputIdle(process, 200) == WAIT_TIMEOUT)
            if (WaitForSingleObject(process, 0) != WAIT_TIMEOUT) return;
    }

    // The folder of Setup's request, --check-files "C:\Program Files\FileCat": empty for any other command line.
    std::wstring FolderToCheck(const wchar_t* arguments)
    {
        const std::wstring request = L"--check-files \"";
        if (wcsncmp(arguments, request.c_str(), request.size()) != 0) return {};
        std::wstring folder = arguments + request.size();
        // The quote that ends the folder ends the command line.
        if (folder.empty() || folder.find(L'"') != folder.size() - 1) return {};
        folder.pop_back();
        return folder;
    }

    // What the checking threads share. It is never freed: when the time is up, threads may still be waiting for Windows.
    struct FileCheck
    {
        std::wstring folder;
        std::vector<std::wstring> files;
        std::atomic<size_t> next{ 0 };
        std::atomic<bool> failed{ false };
    };

    bool EndsWith(const std::wstring& name, const wchar_t* ending)
    {
        size_t length = wcslen(ending);
        return name.size() >= length && _wcsicmp(name.c_str() + name.size() - length, ending) == 0;
    }

    // Programs and libraries in the folder and its subfolders, without following a link or a mount point. Setup's
    // uninstaller is left out: starting FileCat does not load it.
    void CollectProgramFiles(const std::wstring& folder, std::vector<std::wstring>& files)
    {
        WIN32_FIND_DATAW found{};
        HANDLE search = FindFirstFileW((folder + L"\\*").c_str(), &found);
        if (search == INVALID_HANDLE_VALUE) return;
        do
        {
            std::wstring name = found.cFileName;
            if (name == L"." || name == L".." || found.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) continue;
            if (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) CollectProgramFiles(folder + L"\\" + name, files);
            else if (EndsWith(name, L".dll") || (EndsWith(name, L".exe") && _wcsnicmp(name.c_str(), L"unins", 5) != 0))
                files.push_back(folder + L"\\" + name);
        } while (FindNextFileW(search, &found));
        FindClose(search);
    }

    // Maps a program file as Windows' loader does before it runs any of it, and lets go of it again: nothing in the file
    // is run, but Windows checks it.
    bool Check(const std::wstring& path)
    {
        HANDLE file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_EXECUTE,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (file == INVALID_HANDLE_VALUE) return false;
        HANDLE image = CreateFileMappingW(file, nullptr, PAGE_EXECUTE_READ | SEC_IMAGE, 0, 0, nullptr);
        if (image) CloseHandle(image);
        CloseHandle(file);
        return image != nullptr;
    }

    DWORD WINAPI CheckNextFiles(void* argument)
    {
        auto& check = *static_cast<FileCheck*>(argument);
        for (size_t index; (index = check.next.fetch_add(1)) < check.files.size();)
            if (!Check(check.files[index])) check.failed = true;
        return 0;
    }

    DWORD WINAPI CheckFolder(void* argument)
    {
        auto& check = *static_cast<FileCheck*>(argument);
        try
        {
            CollectProgramFiles(check.folder, check.files);
            HANDLE threads[CheckThreads];
            DWORD count = 0;
            for (int i = 0; i < CheckThreads; i++)
                if (HANDLE thread = CreateThread(nullptr, 0, CheckNextFiles, &check, 0, nullptr)) threads[count++] = thread;
            if (count == 0 || WaitForMultipleObjects(count, threads, TRUE, INFINITE) == WAIT_FAILED) return SomeFilesNotChecked;
            return check.files.empty() || check.failed ? SomeFilesNotChecked : 0;
        }
        catch (...) { return SomeFilesNotChecked; }
    }

    // Setup's request, after it has copied the files. When FileCat first loads a program file that is new to the PC,
    // Windows' code integrity check may hold it for up to about ten seconds, one file after another, so the window of a
    // fresh installation came after half a minute or more. This has the files of the installation checked side by side
    // instead, while Setup still shows its progress. It changes no setting of any protection, and gives up after two
    // minutes, whether it still looks for the files or waits for Windows: FileCat then waits for the rest itself. Its
    // exit code is 0 when every file was checked.
    //
    // Setup runs as administrator, and the folder may be one that ordinary accounts can write to. So Setup starts its own
    // temporary copy of this program and names the folder, and nothing in that folder is run.
    [[noreturn]] void CheckFiles(const std::wstring& folder)
    {
        auto check = new FileCheck;
        check->folder = folder;
        DWORD result = SomeFilesNotChecked;
        HANDLE work = CreateThread(nullptr, 0, CheckFolder, check, 0, nullptr);
        if (work && WaitForSingleObject(work, CheckLimitMs) == WAIT_OBJECT_0) GetExitCodeThread(work, &result);
        ExitProcess(result); // After the time limit, threads may still be waiting.
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    fc_select_language_w(__argc, __wargv, 1);
    try
    {
        // Anything loaded later comes from the system folder only, never from this folder, the working folder or PATH.
        if (!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32))
            return Refuse(FC_MSG_FileCatCouldNotLimitWhereIts);
        std::vector<wchar_t> module(PathLimit), system(PathLimit);
        DWORD count = GetModuleFileNameW(nullptr, module.data(), PathLimit);
        if (!count || count >= PathLimit) return Refuse(FC_MSG_FileCatsAdministratorLauncherCouldNotFind);
        std::wstring self(module.data(), count);
        auto split = self.find_last_of(L'\\');
        if (split == std::wstring::npos) return Refuse(FC_MSG_FileCatsAdministratorLauncherCouldNotFind);
        if (std::wstring folder = FolderToCheck(Arguments(GetCommandLineW())); !folder.empty()) CheckFiles(folder);
        std::wstring target = self.substr(0, split) + L"\\FileCat.exe";
        count = GetSystemDirectoryW(system.data(), PathLimit);
        if (!count || count >= PathLimit || !SetCurrentDirectoryW(system.data()))
            return Refuse(FC_MSG_FileCatsAdministratorLauncherCouldNotUse);
        if (!ClearRuntimeEnvironment())
            return Refuse(FC_MSG_FileCatsAdministratorLauncherCouldNotRemove);

        std::wstring command = L"\"" + target + L"\"";
        const wchar_t* arguments = Arguments(GetCommandLineW());
        if (*arguments) command.append(L" ").append(arguments);
        std::vector<wchar_t> commandLine(command.begin(), command.end());
        commandLine.push_back(L'\0');

        STARTUPINFOW own{};
        own.cb = sizeof(own);
        GetStartupInfoW(&own);
        STARTUPINFOW startup{};
        startup.cb = sizeof(startup);
        if (own.dwFlags & STARTF_USESHOWWINDOW)
        {
            startup.dwFlags = STARTF_USESHOWWINDOW;
            startup.wShowWindow = own.wShowWindow;
        }
        PROCESS_INFORMATION child{};
        // No inherited handles and no environment block: FileCat gets this process's environment, cleaned above.
        if (!CreateProcessW(target.c_str(), commandLine.data(), nullptr, nullptr, FALSE, CREATE_SUSPENDED, nullptr,
                system.data(), &startup, &child))
        {
            const std::wstring error = std::to_wstring(GetLastError());
            const wchar_t* const values[] = { target.c_str(), error.c_str() };
            std::vector<wchar_t> reason(PathLimit + 1024);
            fc_format_w(reason.data(), reason.size(), FC_MSG_FileCatCouldNotStartPathAs, 2, values);
            return Refuse(reason.data());
        }
        // The person asked for this window: let it come to the front as FileCat.exe started directly would.
        AllowSetForegroundWindow(child.dwProcessId);
        if (ResumeThread(child.hThread) == static_cast<DWORD>(-1))
        {
            TerminateProcess(child.hProcess, Refused);
            CloseHandle(child.hThread);
            CloseHandle(child.hProcess);
            return Refuse(FC_MSG_FileCatsAdministratorLauncherCouldNotStart);
        }
        CloseHandle(child.hThread);

        WaitForStartup(child.hProcess);
        // Waiting for messages makes this process idle, which ends the ordinary window's wait for it.
        MSG message;
        PeekMessageW(&message, nullptr, 0, 0, PM_NOREMOVE);
        for (;;)
        {
            DWORD wait = MsgWaitForMultipleObjectsEx(1, &child.hProcess, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
            if (wait == WAIT_OBJECT_0 + 1)
            {
                while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&message);
                continue;
            }
            if (wait != WAIT_OBJECT_0) WaitForSingleObject(child.hProcess, INFINITE);
            break;
        }
        DWORD code = Refused;
        if (!GetExitCodeProcess(child.hProcess, &code)) code = Refused;
        CloseHandle(child.hProcess);
        return static_cast<int>(code);
    }
    catch (...) { return Refused; }
}
