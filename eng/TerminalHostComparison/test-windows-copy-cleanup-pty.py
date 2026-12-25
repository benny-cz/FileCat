"""Exercise a real incomplete-copy journal and its reviewed cleanup in a hidden Windows ConPTY."""

import ctypes
import ctypes.wintypes as w
from datetime import datetime, timezone
import json
import os
import shutil
import struct
import sys
import tempfile
import time
import uuid
import zlib

if os.environ.get('FILECAT_PYTE_PATH'):
    sys.path.insert(0, os.environ['FILECAT_PYTE_PATH'])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from conpty import ConPty  # noqa: E402

native = ctypes.WinDLL('kernel32', use_last_error=True)
native.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, ctypes.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
native.CreateFileW.restype = w.HANDLE
native.GetFileInformationByHandleEx.argtypes = [w.HANDLE, w.INT, ctypes.c_void_p, w.DWORD]
native.GetFileInformationByHandleEx.restype = w.BOOL
native.CloseHandle.argtypes = [w.HANDLE]


def identity_and_creation(path):
    handle = native.CreateFileW(path, 0x80, 7, None, 3, 0x02000000, None)
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        file_id = ctypes.create_string_buffer(24)
        basic = ctypes.create_string_buffer(40)
        if not native.GetFileInformationByHandleEx(handle, 18, file_id, 24):
            raise ctypes.WinError(ctypes.get_last_error())
        if not native.GetFileInformationByHandleEx(handle, 0, basic, 40):
            raise ctypes.WinError(ctypes.get_last_error())
        volume = struct.unpack_from('<Q', file_id.raw)[0]
        identity = f'{volume:016X}:{file_id.raw[8:24].hex().upper()}'
        created = f'{struct.unpack_from("<Q", basic.raw)[0]:016X}'
        return identity, created
    finally:
        native.CloseHandle(handle)


def write_record(output, record):
    payload = json.dumps(record, separators=(',', ':'), ensure_ascii=True).encode('utf-8')
    output.write(f'{zlib.crc32(payload):08x} '.encode('ascii') + payload + b'\n')


def check(name, condition):
    print(('PASS ' if condition else 'FAIL ') + name)
    if not condition:
        raise AssertionError(name)


command = os.path.abspath(sys.argv[1])
show_screen = '--show-screen' in sys.argv[2:]
large_manifest = '--large-manifest' in sys.argv[2:]
root = tempfile.mkdtemp(prefix='filecat-win-cleanup-')
data, left, right = (os.path.join(root, name) for name in ('data', 'left', 'right'))
journals = os.path.join(data, 'local', 'journal')
for path in (left, right, journals):
    os.makedirs(path)
source = os.path.join(left, 'source.bin')
artifact = os.path.join(right, 'source.bin')
source_roots = []
if large_manifest:
    for index in range(64):
        other = os.path.join(left, f'other-{index:02}.bin')
        with open(other, 'wb') as output:
            output.write(b'other')
        source_roots.append(other)
source_roots.append(source)
with open(source, 'wb') as output:
    output.write(b'A\0a')
with open(artifact, 'wb') as output:
    output.write(b'A')
identity, created = identity_and_creation(artifact)
job_id = uuid.uuid4().hex
journal = os.path.join(journals, f'job-{datetime.now(timezone.utc):%Y%m%d%H%M%S}-{job_id[:8]}.fcj')
with open(journal, 'wb') as output:
    write_record(output, {
        't': 'begin', 'id': job_id, 'kind': 'Copy', 'title': 'Interrupted Windows F5 fixture',
        'undoOf': None, 'created': datetime.now(timezone.utc).isoformat(),
        'sources': source_roots[:64], 'sourceCount': len(source_roots),
        'dest': json.dumps({'s': 'fs', 'p': right}, separators=(',', ':')),
        'newName': None, 'transferIntent': None,
        'transferIntentProblem': 'Reviewed source and destination need fresh review.',
    })
    write_record(output, {
        't': 'copy-artifact', 'v': 3, 'src': source, 'dst': artifact,
        'path': artifact, 'identity': identity, 'birth': created, 'length': 3,
    })
if large_manifest:
    with open(journal + '.sources', 'wb') as output:
        output.write(('\n'.join(source_roots) + '\n').encode('utf-8'))

tty = None
try:
    env = dict(os.environ, FILECAT_UI_LANGUAGE='en')
    env.pop('NO_COLOR', None)
    tty = ConPty([command, '--human-check', '--data', data, '--left', left, '--right', right],
                 cols=80, rows=24, env=env)
    check('starts with panels', tty.wait('ACTIVE'))
    tty.send('\x1b[24~')  # F12 Operations
    check('Operations opens', tty.wait('Operations'))
    tty.send('i')
    check('interrupted copy is shown', tty.wait('Interrupted copy review'))
    check('journal scan finds the fixture', tty.wait('Interrupted Windows F5 fixture'))
    if large_manifest:
        check('full source count appears', '65 source roots' in tty.text())
    if show_screen:
        print('INTERRUPTED SCREEN\n' + tty.text())
    check('Windows receipt has a creation timestamp', 'creation time' in tty.text())
    check('read-only evidence does not claim copied bytes', 'bytes unverified' in tty.text())
    check('cleanup review is offered', 'C Cleanup review' in tty.text())
    tty.send('c')
    check('exact cleanup confirmation opens', tty.wait('Delete incomplete copy artifact?'))
    check('approval describes the source-byte recheck', 'source bytes' in tty.text())
    if show_screen:
        print('CLEANUP SCREEN\n' + tty.text())
    check('source and artifact are still present before approval',
          open(source, 'rb').read() == b'A\0a' and open(artifact, 'rb').read() == b'A')
    tty.send('\x1b')
    check('Escape keeps the incomplete artifact', tty.wait('Interrupted copy review') and
          open(artifact, 'rb').read() == b'A')
    tty.send('c')
    check('cleanup can be reviewed again', tty.wait('Delete incomplete copy artifact?'))
    tty.send('d')
    check('native cleanup reports removal', tty.wait('exact incomplete Windows copy output was removed'))
    check('only the incomplete output was removed', not os.path.exists(artifact) and open(source, 'rb').read() == b'A\0a')
    records = [json.loads(line.split(' ', 1)[1]) for line in open(journal, encoding='utf-8')]
    check('journal records durable intent and result',
          any(record.get('t') == 'copy-cleanup-intent' and record.get('v') == 3 for record in records) and
          any(record.get('t') == 'copy-cleanup-result' and record.get('outcome') == 'removed' for record in records))
    tty.send('\x1b')
    tty.send('\x1b')
    tty.send('\x1b[21~')  # F10
    check('exits cleanly', tty.exit_code(20) == 0)
    print('RESULT PASS')
except Exception:
    if tty is not None:
        print('SCREEN:', tty.text().encode('ascii', 'backslashreplace').decode('ascii')[-2500:])
    print('RESULT FAIL')
    raise
finally:
    if tty is not None:
        tty.close()
    for _ in range(20):
        try:
            shutil.rmtree(root)
            break
        except OSError:
            time.sleep(0.5)
