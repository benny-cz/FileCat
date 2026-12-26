/* Prints the arguments of its command line as the C runtime splits it, for the launchers, and as CommandLineToArgvW does, for the
   administrator helper: the number of the arguments and then each one, every item with a NUL. NativeTextTests starts it with
   the command lines of arguments.tsv. */
#include <windows.h>
#include <shellapi.h>
#include <fcntl.h>
#include <io.h>
#include <stdio.h>

static void put(int count, wchar_t **items)
{
    char bytes[4096];
    int length = snprintf(bytes, sizeof bytes, "%d", count - 1);
    fwrite(bytes, 1, (size_t)length + 1, stdout);
    for (int i = 1; i < count; ++i)
    {
        length = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, items[i], -1, bytes, sizeof bytes, NULL, NULL);
        fwrite(bytes, 1, (size_t)length, stdout);
    }
}

int wmain(int argc, wchar_t **argv)
{
    int count = 0;
    wchar_t **split = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!split) return 1;
    _setmode(_fileno(stdout), _O_BINARY);
    put(argc, argv);
    put(count, split);
    return 0;
}
