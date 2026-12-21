/* Native entry for the explicit root TUI. A supported root launch begins here, before .NET reads runtime overrides.
 * The installed payload and every ancestor must belong to root and be non-writable by other accounts; only root-owned
 * sticky directories (such as /tmp) may be writable. This lets a root-owned unpacked tarball run without trusting a
 * caller-controlled executable. No caller path or program name is resolved through PATH.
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

static int refuse(const char *why)
{
    fprintf(stderr, "filecat-tui-admin: %s\n", why);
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
    if (getuid() != 0 || geteuid() != 0)
        return refuse("run this launcher with root authority from an administrator-owned installation.");
    char raw[PATH_MAX], self[PATH_MAX], target[PATH_MAX];
#ifdef __APPLE__
    uint32_t size = sizeof raw;
    if (_NSGetExecutablePath(raw, &size) != 0)
        return refuse("could not identify the installed launcher.");
#else
    ssize_t size = readlink("/proc/self/exe", raw, sizeof raw - 1);
    if (size <= 0 || size >= (ssize_t)sizeof raw - 1)
        return refuse("could not identify the installed launcher.");
    raw[size] = '\0';
#endif
    if (!realpath(raw, self) || !trusted_path(self))
        return refuse("the launcher or an ancestor is not root-owned and protected.");
    char *slash = strrchr(self, '/');
    if (!slash) return refuse("could not identify the installed launcher folder.");
    *slash = '\0';
    if (snprintf(target, sizeof target, "%s/filecat-tui", self) >= (int)sizeof target ||
        !realpath(target, raw) || strcmp(target, raw) != 0 || !trusted_path(target))
        return refuse("the managed apphost or an ancestor is not root-owned and protected.");

    char term[80], lang[80];
    safe_value(term, sizeof term, "TERM", getenv("TERM"), "xterm-256color");
    safe_value(lang, sizeof lang, "LANG", getenv("LANG"), "C.UTF-8");
    char *environment[] = { "PATH=/usr/bin:/bin", "HOME=/", term, lang,
                            "FILECAT_TUI_ELEVATED_BOOTSTRAP=1", NULL };
    char **child = calloc((size_t)argc + 2, sizeof *child);
    if (!child) return refuse("could not allocate the child arguments.");
    child[0] = target;
    for (int i = 1; i < argc; ++i) child[i] = argv[i];
    child[argc] = "--elevated";
    execve(target, child, environment);
    fprintf(stderr, "filecat-tui-admin: could not start the protected apphost (errno %d).\n", errno);
    return 65;
}
