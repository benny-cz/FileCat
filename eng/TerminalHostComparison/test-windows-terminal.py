"""Drive a Windows filecat-tui.exe through a pseudo console (ConPTY) and check screens and the resulting files.

    python test-windows-terminal.py PATH\\filecat-tui.exe [--human-check] [--properties] [--recycle-bin] [--handoff] [--rename] [--move] [--replace-move] [--keep-existing-move]

Every run keeps FileCat state and journals in a private --data folder under the temporary fixture. With --human-check,
the launch guard uses session-local names and the account owner lives in that folder; an installed build still uses the
Global launch names and account-wide mutation owner. Deletion is permanent and inside the fixture; only with
--recycle-bin does F8 move one fixture file to this user's Recycle Bin, where the bytes are checked and exactly that item
is then purged. Needs pyte (FILECAT_PYTE_PATH or installed) and Windows 10 1809 or later.
"""
import argparse
import glob
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import time

if os.environ.get('FILECAT_PYTE_PATH'):
    sys.path.insert(0, os.environ['FILECAT_PYTE_PATH'])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from conpty import ConPty  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument('command')
parser.add_argument('--human-check', action='store_true')
parser.add_argument('--properties', action='store_true')
parser.add_argument('--recycle-bin', action='store_true')
parser.add_argument('--handoff', action='store_true')
parser.add_argument('--rename', action='store_true')
parser.add_argument('--move', action='store_true')
move_outcome = parser.add_mutually_exclusive_group()
move_outcome.add_argument('--replace-move', action='store_true')
move_outcome.add_argument('--keep-existing-move', action='store_true')
args = parser.parse_args()
ESC = '\x1b'
KEYS = {'up': ESC + '[A', 'down': ESC + '[B', 'home': ESC + '[H', 'end': ESC + '[F', 'enter': '\r', 'tab': '\t',
        'esc': ESC, 'f2': ESC + 'OQ', 'f3': ESC + 'OR', 'f4': ESC + 'OS', 'f5': ESC + '[15~', 'f6': ESC + '[17~', 'f7': ESC + '[18~', 'f10': ESC + '[21~', 'f12': ESC + '[24~',
        'f8': ESC + '[19~', 'shift-f8': ESC + '[19;2~', 'back': '\x7f'}
root = tempfile.mkdtemp(prefix='filecat-win-')
data, left, right = (os.path.join(root, name) for name in ('data', 'left', 'right'))
for folder in (data, left, right):
    os.mkdir(folder)
payload = bytes(range(256)) * 64
with open(os.path.join(left, 'a.bin'), 'wb') as f:
    f.write(payload)
with open(os.path.join(left, 'notes.txt'), 'w', encoding='utf-8') as f:
    f.write('first line\nthe MARK line\nlast line\n')
binned = os.path.join(left, 'zz-bin-me.txt')
binned_bytes = ('recycled by the FileCat terminal test ' + os.path.basename(root)).encode()
if args.recycle_bin:
    with open(binned, 'wb') as f:
        f.write(binned_bytes)
ok = True


def bin_entries(original):
    """This user's Recycle Bin records on the fixture's drive whose original path is exactly `original` ($I, $R pairs)."""
    sid = subprocess.run(['whoami', '/user', '/fo', 'csv', '/nh'], capture_output=True, text=True).stdout.strip().split(',')[-1].strip('"')
    folder = os.path.join(os.path.splitdrive(original)[0] + os.sep, '$Recycle.Bin', sid)
    found = []
    for name in os.listdir(folder) if os.path.isdir(folder) else []:
        if not name.startswith('$I'):
            continue
        record = open(os.path.join(folder, name), 'rb').read()
        version = struct.unpack_from('<q', record, 0)[0]
        if version == 2:
            count = struct.unpack_from('<i', record, 24)[0]
            path = record[28:28 + 2 * count].decode('utf-16-le').rstrip(chr(0))
        else:
            path = record[24:24 + 520].decode('utf-16-le').split(chr(0))[0]
        if os.path.normcase(path) == os.path.normcase(original):
            found.append((os.path.join(folder, name), os.path.join(folder, '$R' + name[2:])))
    return found


def journal_end_states():
    """The end states of the fixture's job journals, oldest journal first."""
    states = []
    for journal in sorted(glob.glob(os.path.join(data, '**', 'job-*.fcj'), recursive=True), key=os.path.getmtime):
        for line in open(journal, encoding='utf-8', errors='replace'):
            parts = line.strip().split(' ', 1)
            if len(parts) == 2 and parts[1].startswith('{'):
                record = json.loads(parts[1])
                if record.get('t') == 'end':
                    states.append(record.get('state'))
    return states


def check(name, condition):
    global ok
    print(('PASS ' if condition else 'FAIL ') + name)
    ok &= bool(condition)


argv = [args.command] + (['--human-check'] if args.human_check else []) + ['--data', data, '--left', left, '--right', right]
env = dict(os.environ, FILECAT_UI_LANGUAGE='en')
env.pop('NO_COLOR', None)
if args.handoff:
    # A console-only editor child; it changes only this test's file and never opens a desktop window.
    script = os.path.join(root, 'editor handoff.ps1')
    with open(script, 'w', encoding='utf-8') as f:
        f.write('param([string]$target)\n'
                'if ([IO.File]::ReadAllText($target).Contains("EDITED-BY-HANDOFF")) {\n'
                '  Write-Output "EDITOR-WAITING"\n  Start-Sleep -Seconds 12\n'
                '} else {\n  [IO.File]::AppendAllText($target, "`nEDITED-BY-HANDOFF")\n'
                '  Write-Output "EDITOR_DONE"\n}\n')
    env['VISUAL'] = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + script.replace('\\', '/') + '"'
tty = ConPty(argv, cols=100, rows=30, env=env)
try:
    def send(*keys, settle=0.3):
        for key in keys:
            tty.send(KEYS.get(key, key), settle)

    check('starts with panels', tty.wait('ACTIVE'))
    check('both files listed', tty.wait('notes.txt') and 'a.bin' in tty.text())

    # F5 on a.bin: the review, Enter starts it, and the bytes and journal are checked on disk.
    send('home')
    for _ in range(4):
        if '>  a.bin' in tty.text():
            break
        send('down')
    check('a.bin focused', '>  a.bin' in tty.text())
    send('f5')
    check('copy review ready', tty.wait('F8 Start'))
    send('enter')
    target = os.path.join(right, 'a.bin')
    end = time.time() + 20
    while time.time() < end and not (os.path.exists(target) and os.path.getsize(target) == len(payload)):
        time.sleep(0.1)
    time.sleep(0.5)
    check('copied bytes match', os.path.exists(target) and open(target, 'rb').read() == payload)
    check('one journal ended Completed', journal_end_states() == ['Completed'])

    # F3 reads notes.txt; / finds a word and the view starts at its line.
    send('home')
    for _ in range(5):
        if '>  notes.txt' in tty.text():
            break
        send('down')
    if args.properties:
        check('properties source focused', '>  notes.txt' in tty.text())
        note_path = os.path.join(left, 'notes.txt')
        original = open(note_path, 'rb').read()
        states_before = journal_end_states()
        send('a')
        check('Windows properties show held native metadata',
              tty.wait('PROPERTIES / LOCAL ENTRY') and tty.wait('Identity') and
              'Created' in tty.text() and 'Modified' in tty.text() and
              'Could not read item properties.' not in tty.text())
        check('properties inspect without a job or file change',
              journal_end_states() == states_before and open(note_path, 'rb').read() == original)
        # R must replace the detached observation when another process replaces the name.
        replacement = os.path.join(root, 'replacement-note.txt')
        with open(replacement, 'wb') as f:
            f.write(original + b' external replacement')
        os.replace(replacement, note_path)
        send('r')
        check('properties refresh the replacement size',
              tty.wait('Size  ' + str(len(original) + len(b' external replacement')) + ' bytes'))
        check('properties refresh stays read only', journal_end_states() == states_before)
        send('esc')
        check('properties return to panels', tty.wait('ACTIVE'))
    send('f3')
    check('viewer shows the file', tty.wait('first line'))
    send('/')
    send(*'MARK', settle=0.05)
    send('enter')
    check('search finds the word', tty.wait('Found at'))
    send('esc')
    check('back to the panels', tty.wait('ACTIVE'))

    if args.handoff:
        # F4 returns only after the external editor exits; the same session then refreshes its panels.
        send('f4')
        check('editor handoff returns to FileCat', tty.wait('Back from powershell.exe; panels rechecked.', 30))
        check('editor changed only the focused file',
              open(os.path.join(left, 'notes.txt'), encoding='utf-8').read().endswith('\nEDITED-BY-HANDOFF'))
        send('f4')
        check('foreground editor waits for input', tty.wait('EDITOR-WAITING', 15))
        tty.send('\x03', 0.1)
        interrupted = tty.wait('panels rechecked.', 6) and tty.exit_code(0.1) is None and '=^.^= ACTIVE' in tty.text()
        check('Ctrl+C ends only the editor and returns to FileCat promptly', interrupted)
        if not interrupted:
            raise SystemExit(1)
        # Ctrl+O gives cmd.exe the active folder and the console; exit resumes FileCat.
        send('\x0f')
        check('shell handoff starts in the active folder', tty.wait('filecat-tui: shell in', 20))
        tty.send('echo shell-marker>shell-out.txt\r', 0.3)
        tty.send('exit\r', 0.3)
        check('shell handoff returns to FileCat', tty.wait('Back from the shell; panels rechecked.', 20))
        marker = os.path.join(left, 'shell-out.txt')
        check('shell command wrote only in the active folder',
              os.path.isfile(marker) and open(marker, encoding='utf-8').read().strip() == 'shell-marker')

    if args.rename:
        send('home')
        for _ in range(6):
            if '>  a.bin' in tty.text():
                break
            send('down')
        check('rename source focused', '>  a.bin' in tty.text())
        send('f2')
        check('rename review opened', tty.wait('Rename one item'))
        send('\x15')
        renamed = os.path.join(left, 'renamed.bin')
        send(*renamed, settle=0.01)
        check('rename ready with exact destination', tty.wait('F8 Start') and 'renamed.bin' in tty.text())
        send('f8')
        deadline = time.time() + 20
        while time.time() < deadline and not os.path.exists(renamed):
            time.sleep(0.1)
        if not os.path.exists(renamed):
            print('F2 screen:', tty.text()[-2400:].encode('ascii', 'backslashreplace').decode('ascii'))
            for path in glob.glob(os.path.join(data, '**', 'job-*.fcj'), recursive=True):
                print('F2 journal:', open(path, encoding='utf-8', errors='replace').read()[-2400:])
        check('reviewed F2 moved exact bytes',
              os.path.isfile(renamed) and open(renamed, 'rb').read() == payload and
              not os.path.exists(os.path.join(left, 'a.bin')))
        check('rename journal completed', journal_end_states() == ['Completed', 'Completed'])

    if args.move or args.replace_move or args.keep_existing_move:
        source_note = os.path.join(left, 'notes.txt')
        note_bytes = open(source_note, 'rb').read()
        moved_note = os.path.join(right, 'notes.txt')
        if args.replace_move or args.keep_existing_move:
            with open(moved_note, 'wb') as f:
                f.write(b'old target bytes\x00')
        send('home')
        for _ in range(7):
            if '>  notes.txt' in tty.text():
                break
            send('down')
        check('move source focused', '>  notes.txt' in tty.text())
        send('f6')
        check('move review shows source and target', tty.wait('Move 1 item') and
              'notes.txt' in tty.text() and tty.wait('F8 Start'))
        send('enter')
        if args.replace_move or args.keep_existing_move:
            check('conflict reaches Operations', tty.wait('decision pending F12'))
            send('f12')
            check('waiting move is selected in Operations', tty.wait('Decision pending. Enter opens the review.'))
            send('enter')
            if args.replace_move:
                check('conflict offers reviewed replacement', tty.wait('R Replace') and
                      'Incoming' in tty.text() and 'Existing' in tty.text() and
                      'Undo cannot restore the old bytes.' in tty.text())
                send('r')
            else:
                check('conflict offers moving the old file aside', tty.wait('E Move old aside') and
                      'If the incoming move fails, the old file stays at that sibling name.' in tty.text())
                send('e')
        deadline = time.time() + 20
        while time.time() < deadline and not os.path.isfile(moved_note):
            time.sleep(0.1)
        if not os.path.isfile(moved_note):
            print('F6 screen:', tty.text()[-2400:].encode('ascii', 'backslashreplace').decode('ascii'))
            for path in glob.glob(os.path.join(data, '**', 'job-*.fcj'), recursive=True):
                print('F6 journal:', open(path, encoding='utf-8', errors='replace').read()[-2400:])
        check('reviewed F6 moved exact bytes', os.path.isfile(moved_note) and
              open(moved_note, 'rb').read() == note_bytes and not os.path.exists(source_note))
        if args.replace_move:
            check('replaced target has no retained backup', not glob.glob(os.path.join(right, '.filecat-replaced-*.bak')))
        if args.keep_existing_move:
            retained = [path for path in glob.glob(os.path.join(right, 'notes*.txt')) if path != moved_note]
            check('old target retained at one sibling', len(retained) == 1 and
                  open(retained[0], 'rb').read() == b'old target bytes\x00')
        check('move journal completed', journal_end_states() == ['Completed'] * (3 if args.rename else 2))
        if args.replace_move or args.keep_existing_move:
            send('esc')
            check('back to panels after resolving conflict', tty.wait('ACTIVE'))

    # D analyzes the folder with the Windows analysis backend; M shows file sizes, where a.bin leads.
    send('d')
    check('disk usage scanned', tty.wait('DISK USAGE') and tty.wait('Done:'))
    send('m')
    check('disk usage by file size', tty.wait('measure: file size') and tty.wait('16.0 KiB'))
    send('esc')
    check('disk usage closed', tty.wait('ACTIVE'))

    # Legacy CSI keys never end the session.
    for sequence in ('\x1b[7~', '\x1b[8~', '\x1b[25~', '\x1b[99~'):
        tty.send(sequence, 0.3)
    send('esc')
    check('legacy keys leave the session running', tty.exit_code(0.1) is None and tty.wait('ACTIVE'))

    # F7 with punctuation, edited mid-line.
    send('f7')
    check('create review', tty.wait('CREATE'))
    send(*'a-b;c(1),d', settle=0.05)
    send('home')
    send('X')
    send('enter')
    folder = os.path.join(left, 'Xa-b;c(1),d')
    end = time.time() + 20
    while time.time() < end and not os.path.isdir(folder):
        time.sleep(0.1)
    check('folder created with the exact name', os.path.isdir(folder))

    # Shift+F8 deletes it permanently (inside the fixture) only after the typed confirmation; never another row.
    tty.wait('Xa-b;c(1),d')
    send('home')
    for _ in range(6):
        if '>  Xa-b;c(1),d' in tty.text():
            break
        send('down')
    if not ('>  Xa-b;c(1),d' in tty.text() and os.path.isdir(folder)):
        check('the created folder is focused for deletion', False)
        raise SystemExit(1)
    send('shift-f8')
    check('permanent deletion review', tty.wait('DELETE PERMANENTLY'))
    send('enter')
    check('not deleted without the typed word', os.path.isdir(folder))
    send(*'delete', settle=0.05)
    send('enter')
    end = time.time() + 20
    while time.time() < end and os.path.isdir(folder):
        time.sleep(0.1)
    check('folder deleted after the typed confirmation', not os.path.exists(folder))

    if args.recycle_bin:
        # F8 moves one fixture file to the Recycle Bin: the review names it, the bytes arrive there, the job completes.
        send('end')
        check('file to recycle focused', tty.wait('>  zz-bin-me.txt'))
        send('f8')
        check('Recycle Bin review', tty.wait('MOVE TO RECYCLE BIN') and tty.wait('go to the Recycle Bin'))
        send('enter')
        end = time.time() + 20
        while time.time() < end and os.path.exists(binned):
            time.sleep(0.1)
        time.sleep(0.5)
        entries = bin_entries(binned)
        check('moved to the Recycle Bin with its bytes',
              not os.path.exists(binned) and len(entries) == 1 and open(entries[0][1], 'rb').read() == binned_bytes)
        check('the recycle job ended Completed', journal_end_states()[-1:] == ['Completed'])

    send('f10')
    code = tty.exit_code(20)
    check('exit 0', code == 0)
finally:
    tty.close()
    if args.recycle_bin:
        # Exactly this test's item leaves the bin, whatever happened above.
        for record, item in bin_entries(binned):
            if os.path.isdir(item):
                shutil.rmtree(item)
            elif os.path.exists(item):
                os.remove(item)
            os.remove(record)
        check('nothing of the test stays in the Recycle Bin', not bin_entries(binned))
    for _ in range(20):
        try:
            shutil.rmtree(root)
            break
        except OSError:
            time.sleep(0.5)
print('RESULT', 'PASS' if ok else 'FAIL')
sys.exit(0 if ok else 1)
