/* Native entry for the explicit root TUI. A supported root launch begins here, before .NET reads runtime overrides.
 * The installed payload and every ancestor must belong to root and be non-writable by other accounts; only root-owned
 * sticky directories (such as /tmp) may be writable. This lets a root-owned unpacked tarball run without trusting a
 * caller-controlled executable. No caller path or program name is resolved through PATH.
 * Its texts are in eng/localization/messages/FileCat.Native/TerminalAdminUnix.messages.json; the build writes them into
 * filecat_text.h.
 */
#define _XOPEN_SOURCE 700
#include <errno.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <unistd.h>
#ifdef __APPLE__
#include <mach-o/dyld.h>
#endif
#include "filecat_text.h"

static int refuse(fc_message why)
{
    fprintf(stderr, "%s\n", fc_text(why));
    return 65;
}

static int trusted_path(const char *path)
{
    char part[PATH_MAX];
    size_t length = strlen(path);
    if (length < 2 || length >= sizeof part || path[0] != '/') return 0;
    struct stat filesystem_root;
    if (lstat("/", &filesystem_root) != 0 || !S_ISDIR(filesystem_root.st_mode) ||
        filesystem_root.st_uid != 0 ||
        ((filesystem_root.st_mode & 0022) && !(filesystem_root.st_mode & S_ISVTX))) return 0;
    memcpy(part, path, length + 1);
    for (size_t i = 1; i <= length; ++i)
    {
        if (part[i] != '/' && part[i] != '\0') continue;
        char saved = part[i];
        part[i] = '\0';
        struct stat facts;
        int okay = lstat(part, &facts) == 0 && facts.st_uid == 0 && !S_ISLNK(facts.st_mode) &&
            ((saved == '\0' && S_ISREG(facts.st_mode) && !(facts.st_mode & 0022)) ||
             (saved == '/' && S_ISDIR(facts.st_mode) &&
              (!(facts.st_mode & 0022) || (facts.st_mode & S_ISVTX))));
        part[i] = saved;
        if (!okay) return 0;
    }
    return 1;
}

static void safe_value(char *to, size_t capacity, const char *name, const char *value, const char *fallback)
{
    size_t n = value ? strlen(value) : 0;
    if (!n || n > 63) value = fallback;
    else for (size_t i = 0; i < n; ++i)
    {
        char c = value[i];
        if (!(c >= 'A' && c <= 'Z') && !(c >= 'a' && c <= 'z') &&
            !(c >= '0' && c <= '9') && c != '_' && c != '-' && c != '.' && c != '+' && c != '@')
        { value = fallback; break; }
    }
    (void)snprintf(to, capacity, "%s=%s", name, value);
}

int main(int argc, char **argv)
{
    char term[80], lang[80];
    safe_value(lang, sizeof lang, "LANG", getenv("LANG"), "C.UTF-8");
    fc_select_language(argc, argv, 1, lang);
    if (fc_is_rtl()) fc_language = 0; /* A terminal may not lay out right-to-left text: those languages are English here. */
    if (getuid() != 0 || geteuid() != 0)
        return refuse(FC_MSG_RunThisLauncherWithRootAuthority);
    char raw[PATH_MAX], self[PATH_MAX], target[PATH_MAX];
#ifdef __APPLE__
    uint32_t size = sizeof raw;
    if (_NSGetExecutablePath(raw, &size) != 0)
        return refuse(FC_MSG_CouldNotIdentifyInstalledLauncher);
#else
    ssize_t size = readlink("/proc/self/exe", raw, sizeof raw - 1);
    if (size <= 0 || size >= (ssize_t)sizeof raw - 1)
        return refuse(FC_MSG_CouldNotIdentifyInstalledLauncher);
    raw[size] = '\0';
#endif
    if (!realpath(raw, self) || !trusted_path(self))
        return refuse(FC_MSG_LauncherAncestorNotRootOwnedProtected);
    char *slash = strrchr(self, '/');
    if (!slash) return refuse(FC_MSG_CouldNotIdentifyInstalledLauncherFolder);
    *slash = '\0';
    if (snprintf(target, sizeof target, "%s/filecat-tui", self) >= (int)sizeof target ||
        !realpath(target, raw) || strcmp(target, raw) != 0 || !trusted_path(target))
        return refuse(FC_MSG_ManagedApphostAncestorNotRootOwned);

    safe_value(term, sizeof term, "TERM", getenv("TERM"), "xterm-256color");
    char *environment[] = { "PATH=/usr/bin:/bin", "HOME=/", term, lang,
                            "FILECAT_TUI_ELEVATED_BOOTSTRAP=1", NULL };
    char **child = calloc((size_t)argc + 2, sizeof *child);
    if (!child) return refuse(FC_MSG_CouldNotAllocateChildArguments);
    child[0] = target;
    for (int i = 1; i < argc; ++i) child[i] = argv[i];
    child[argc] = "--elevated";
    execve(target, child, environment);
    char error[16], line[1024];
    const char *const values[] = { error };
    (void)snprintf(error, sizeof error, "%d", errno);
    (void)fc_format(line, sizeof line, FC_MSG_CouldNotStartProtectedApphostErrno, 1, values);
    fprintf(stderr, "%s\n", line);
    return 65;
}
