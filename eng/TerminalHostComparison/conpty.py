"""A Windows pseudo console (ConPTY) for driving filecat-tui.exe as Windows Terminal would, with screens read by pyte.

    from conpty import ConPty
    with ConPty([r'C:\\path\\filecat-tui.exe', '--version'], cols=100, rows=30) as tty:
        tty.wait('ACTIVE'); tty.send('\\x1b[15~'); print(tty.text())

ConPTY translates the child's console output to VT sequences and our VT input to console input records. It asks for the
cursor position once at startup (ESC [6n); that request is answered like a terminal would. Only kernel32 is used.
"""
import ctypes
import ctypes.wintypes as w
import os
import subprocess
import threading
import time

import pyte  # noqa: E402  (FILECAT_PYTE_PATH or installed)

kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
HPCON = w.HANDLE
EXTENDED_STARTUPINFO_PRESENT = 0x00080000
CREATE_UNICODE_ENVIRONMENT = 0x00000400
PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016


class COORD(ctypes.Structure):
    _fields_ = [('X', w.SHORT), ('Y', w.SHORT)]


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [('cb', w.DWORD), ('lpReserved', w.LPWSTR), ('lpDesktop', w.LPWSTR), ('lpTitle', w.LPWSTR),
                ('dwX', w.DWORD), ('dwY', w.DWORD), ('dwXSize', w.DWORD), ('dwYSize', w.DWORD),
                ('dwXCountChars', w.DWORD), ('dwYCountChars', w.DWORD), ('dwFillAttribute', w.DWORD),
                ('dwFlags', w.DWORD), ('wShowWindow', w.WORD), ('cbReserved2', w.WORD), ('lpReserved2', ctypes.c_void_p),
                ('hStdInput', w.HANDLE), ('hStdOutput', w.HANDLE), ('hStdError', w.HANDLE)]


class STARTUPINFOEXW(ctypes.Structure):
    _fields_ = [('StartupInfo', STARTUPINFOW), ('lpAttributeList', ctypes.c_void_p)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [('hProcess', w.HANDLE), ('hThread', w.HANDLE), ('dwProcessId', w.DWORD), ('dwThreadId', w.DWORD)]


def _check(ok, what):
    if not ok:
        raise ctypes.WinError(ctypes.get_last_error(), what)


kernel32.CreatePseudoConsole.restype = ctypes.c_long
kernel32.CreatePseudoConsole.argtypes = [COORD, w.HANDLE, w.HANDLE, w.DWORD, ctypes.POINTER(HPCON)]
kernel32.ResizePseudoConsole.restype = ctypes.c_long
kernel32.ResizePseudoConsole.argtypes = [HPCON, COORD]
kernel32.ClosePseudoConsole.argtypes = [HPCON]
kernel32.CreatePipe.argtypes = [ctypes.POINTER(w.HANDLE), ctypes.POINTER(w.HANDLE), ctypes.c_void_p, w.DWORD]
kernel32.InitializeProcThreadAttributeList.argtypes = [ctypes.c_void_p, w.DWORD, w.DWORD, ctypes.POINTER(ctypes.c_size_t)]
kernel32.UpdateProcThreadAttribute.argtypes = [ctypes.c_void_p, w.DWORD, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                                               ctypes.c_void_p, ctypes.c_void_p]
kernel32.CreateProcessW.argtypes = [w.LPCWSTR, w.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, w.BOOL, w.DWORD, ctypes.c_void_p,
                                    w.LPCWSTR, ctypes.POINTER(STARTUPINFOEXW), ctypes.POINTER(PROCESS_INFORMATION)]
kernel32.ReadFile.argtypes = [w.HANDLE, ctypes.c_void_p, w.DWORD, ctypes.POINTER(w.DWORD), ctypes.c_void_p]
kernel32.WriteFile.argtypes = [w.HANDLE, ctypes.c_void_p, w.DWORD, ctypes.POINTER(w.DWORD), ctypes.c_void_p]
kernel32.WaitForSingleObject.argtypes = [w.HANDLE, w.DWORD]
kernel32.GetExitCodeProcess.argtypes = [w.HANDLE, ctypes.POINTER(w.DWORD)]
kernel32.TerminateProcess.argtypes = [w.HANDLE, w.UINT]
kernel32.CloseHandle.argtypes = [w.HANDLE]


class ConPty:
    """One child process in a pseudo console of the given size, with its screen kept by pyte."""

    def __init__(self, argv, cols=100, rows=30, env=None, cwd=None):
        self.screen = pyte.Screen(cols, rows)
        self.stream = pyte.ByteStream(self.screen)
        self.raw = bytearray()
        self._lock = threading.Lock()
        in_read, in_write, out_read, out_write = w.HANDLE(), w.HANDLE(), w.HANDLE(), w.HANDLE()
        _check(kernel32.CreatePipe(ctypes.byref(in_read), ctypes.byref(in_write), None, 0), 'CreatePipe input')
        _check(kernel32.CreatePipe(ctypes.byref(out_read), ctypes.byref(out_write), None, 0), 'CreatePipe output')
        self._console = HPCON()
        result = kernel32.CreatePseudoConsole(COORD(cols, rows), in_read, out_write, 0, ctypes.byref(self._console))
        if result != 0:
            raise OSError(f'CreatePseudoConsole failed: 0x{result & 0xFFFFFFFF:08X}')
        # The pseudo console holds its own duplicates of these ends.
        kernel32.CloseHandle(in_read)
        kernel32.CloseHandle(out_write)
        self._input, self._output = in_write, out_read
        size = ctypes.c_size_t()
        kernel32.InitializeProcThreadAttributeList(None, 1, 0, ctypes.byref(size))
        attributes = ctypes.create_string_buffer(size.value)
        _check(kernel32.InitializeProcThreadAttributeList(attributes, 1, 0, ctypes.byref(size)), 'InitializeProcThreadAttributeList')
        _check(kernel32.UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, self._console,
                                                  ctypes.sizeof(HPCON), None, None), 'UpdateProcThreadAttribute')
        info = STARTUPINFOEXW()
        info.StartupInfo.cb = ctypes.sizeof(STARTUPINFOEXW)
        # Null standard handles: otherwise a child of a parent whose output is a pipe writes to that pipe, not the console.
        info.StartupInfo.dwFlags = 0x00000100  # STARTF_USESTDHANDLES
        info.lpAttributeList = ctypes.cast(attributes, ctypes.c_void_p)
        self._attributes = attributes
        process = PROCESS_INFORMATION()
        command = ctypes.create_unicode_buffer(subprocess.list2cmdline(argv))
        block = None
        if env is not None:
            text = ''.join(f'{k}={v}\0' for k, v in sorted(env.items(), key=lambda kv: kv[0].upper())) + '\0'
            block = ctypes.create_unicode_buffer(text, len(text))
        _check(kernel32.CreateProcessW(None, command, None, None, False,
                                       EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT,
                                       ctypes.cast(block, ctypes.c_void_p) if block is not None else None, cwd,
                                       ctypes.byref(info), ctypes.byref(process)), 'CreateProcessW')
        kernel32.CloseHandle(process.hThread)
        self._process = process.hProcess
        self.pid = process.dwProcessId
        self._reader = threading.Thread(target=self._read, daemon=True)
        self._reader.start()

    def _read(self):
        buffer = ctypes.create_string_buffer(65536)
        count = w.DWORD()
        while True:
            if not kernel32.ReadFile(self._output, buffer, len(buffer), ctypes.byref(count), None) or count.value == 0:
                return
            chunk = buffer.raw[:count.value]
            with self._lock:
                self.raw.extend(chunk)
                self.stream.feed(chunk)
            if b'\x1b[6n' in chunk:
                self.send('\x1b[1;1R')

    def send(self, text, settle=0.2):
        data = text.encode('utf-8') if isinstance(text, str) else text
        written = w.DWORD()
        _check(kernel32.WriteFile(self._input, data, len(data), ctypes.byref(written), None), 'WriteFile')
        time.sleep(settle)

    def text(self):
        with self._lock:
            return '\n'.join(self.screen.display)

    def wait(self, fragment, timeout=20):
        end = time.time() + timeout
        while time.time() < end:
            if (fragment(self.text()) if callable(fragment) else fragment in self.text()):
                return True
            time.sleep(0.1)
        print('---- TIMEOUT waiting for', fragment if not callable(fragment) else 'condition')
        # A legacy Windows stdout code page must not hide the screen behind a UnicodeEncodeError.
        print(self.text().encode('ascii', 'backslashreplace').decode('ascii'))
        return False

    def resize(self, cols, rows):
        with self._lock:
            self.screen.resize(rows, cols)
        kernel32.ResizePseudoConsole(self._console, COORD(cols, rows))

    def exit_code(self, timeout=10):
        """The child's exit code once it has ended within the timeout, else None."""
        if kernel32.WaitForSingleObject(self._process, int(timeout * 1000)) != 0:
            return None
        code = w.DWORD()
        kernel32.GetExitCodeProcess(self._process, ctypes.byref(code))
        return code.value

    def close(self):
        if kernel32.WaitForSingleObject(self._process, 0) != 0:
            kernel32.TerminateProcess(self._process, 1)
        kernel32.ClosePseudoConsole(self._console)
        kernel32.CloseHandle(self._input)
        self._reader.join(timeout=5)
        kernel32.CloseHandle(self._output)
        kernel32.CloseHandle(self._process)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()
