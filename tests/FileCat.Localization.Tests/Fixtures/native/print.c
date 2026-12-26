/* Prints what the functions of filecat_text.h give. NativeHeaderTests compiles it with the header of a fixture catalog, for the
   wide functions with WIDE defined.
     select SLOT LANG PROGRAM [ARGUMENT]...  the ID of the selected language, and 1 when it is written from right to left
     texts SLOT LANG PROGRAM [ARGUMENT]...   every message as fc_text gives it, then every one as fc_format does with 0 to 9
     format ARGUMENT...                      the first message with the arguments, in buffers of 1, 2, 3, ... elements: length, text
     write PAGE TEXT ENGLISH                 WIDE alone: a line on standard error, of a program whose console has that code page, or
                                             which has no console, for 0
   LANG is what fc_select_language gets on Linux and macOS. Every item ends with a NUL. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "filecat_text.h"

#ifdef WIDE
#include <fcntl.h>
#include <io.h>
typedef wchar_t letter;
#define TEXT_OF(text) L##text
#define fc_text fc_text_w
#define fc_format fc_format_w
#define fc_select_language(argc, argv, slot, lang) fc_select_language_w(argc, argv, slot)
#define main wmain
#define equal(a, b) (wcscmp(a, b) == 0)
#define number(text) (int)wcstol(text, NULL, 10)

static void put(const wchar_t *text)
{
    char bytes[4096];
    int length = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, text, -1, bytes, sizeof bytes, NULL, NULL);
    if (length > 0) fwrite(bytes, 1, (size_t)length, stdout);
    else fwrite("not valid UTF-16", 1, sizeof "not valid UTF-16", stdout);
}
#else
typedef char letter;
#define TEXT_OF(text) text
#define equal(a, b) (strcmp(a, b) == 0)
#define number(text) atoi(text)

static void put(const char *text) { fwrite(text, 1, strlen(text) + 1, stdout); }
#endif

static void put_number(int value)
{
    char digits[16];
    int length = snprintf(digits, sizeof digits, "%d", value);
    fwrite(digits, 1, (size_t)length + 1, stdout);
}

int main(int argc, letter **argv)
{
    static const letter *const digits[] = { TEXT_OF("0"), TEXT_OF("1"), TEXT_OF("2"), TEXT_OF("3"), TEXT_OF("4"),
                                            TEXT_OF("5"), TEXT_OF("6"), TEXT_OF("7"), TEXT_OF("8"), TEXT_OF("9") };
    static letter buffer[4096];
#ifdef WIDE
    _setmode(_fileno(stdout), _O_BINARY);
    if (argc == 5 && equal(argv[1], L"write"))
    {
        int page = number(argv[2]);
        if (page == 0 ? !FreeConsole() : !SetConsoleOutputCP((UINT)page)) return 5;
        fc_write_error_w(argv[3], argv[4]);
        return 0;
    }
#endif
    if (argc > 1 && equal(argv[1], TEXT_OF("format")))
    {
        size_t whole = fc_format(buffer, sizeof buffer / sizeof *buffer, (fc_message)0, (size_t)argc - 2, (const letter *const *)(argv + 2));
        if (fc_format(NULL, 0, (fc_message)0, 0, NULL) != 0) return 3;
        for (size_t capacity = 1; capacity <= whole + 2; ++capacity)
        {
            /* What stands behind the buffer must stay. */
            buffer[capacity] = '#';
            put_number((int)fc_format(buffer, capacity, (fc_message)0, (size_t)argc - 2, (const letter *const *)(argv + 2)));
            put(buffer);
            if (buffer[capacity] != '#') return 4;
        }
        return 0;
    }
    if (argc < 5) return 2;
    fc_select_language(argc - 4, argv + 4, number(argv[2]), argv[3]);
    if (equal(argv[1], TEXT_OF("select")))
    {
        fwrite(fc_language_ids[fc_language], 1, strlen(fc_language_ids[fc_language]) + 1, stdout);
        put_number(fc_is_rtl());
        return 0;
    }
    for (int i = 0; i < FC_MSG_COUNT; ++i) put(fc_text((fc_message)i));
    for (int i = 0; i < FC_MSG_COUNT; ++i)
    {
        fc_format(buffer, sizeof buffer / sizeof *buffer, (fc_message)i, 10, digits);
        put(buffer);
    }
    return 0;
}
