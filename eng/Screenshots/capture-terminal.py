#!/usr/bin/env python3
"""Drive filecat-tui in a pseudo-terminal over a synthetic showcase and dump screens as JSON cell grids.

    capture-terminal.py FILECAT_TUI OUT_DIR [--cols 120] [--rows 32] [--keep]

The terminal answers the questions a real terminal answers (cursor position, DA1, DECRQM for modes 7 and 2027, OSC 10
and 11 colors), so the session starts as in a dark-background terminal, with Ubuntu's default LS_COLORS (dircolors -b).
Everything lives in a fresh folder, /tmp/demo, removed afterwards unless --keep. pyte comes from
FILECAT_PYTE_PATH (eng/TerminalHostComparison/requirements-pty.txt) or the installed packages. The README's
screens and how they were made: docs/screenshots/CAPTURE-2026-12-10-TUI.md.
"""
import argparse, fcntl, json, os, pty, random, select, shutil, struct, subprocess, sys, tarfile, termios, time, zipfile

parser = argparse.ArgumentParser()
parser.add_argument('command')
parser.add_argument('out')
parser.add_argument('--cols', type=int, default=120)
parser.add_argument('--rows', type=int, default=32)
parser.add_argument('--keep', action='store_true')
args = parser.parse_args()
if os.environ.get('FILECAT_PYTE_PATH'): sys.path.insert(0, os.environ['FILECAT_PYTE_PATH'])
import pyte  # noqa: E402

ROOT = '/tmp/demo'
FG, BG = 'rgb:d3d3/d7d7/cfcf', 'rgb:1e1e/1e1e/1e1e'
KEYS = {'down': b'\x1bOB', 'up': b'\x1bOA', 'home': b'\x1bOH', 'end': b'\x1bOF', 'enter': b'\r', 'esc': b'\x1b',
        'tab': b'\t', 'space': b' ', 'f1': b'\x1bOP', 'f3': b'\x1bOR', 'f5': b'\x1b[15~', 'f8': b'\x1b[19~',
        'f10': b'\x1b[21~', 'f12': b'\x1b[24~'}
NL = b'\n'


def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'wb') as f: f.write(data)


def noise(rnd, size, head=b''):
    block = bytes(rnd.getrandbits(8) for _ in range(65536))
    return head + block * (size // len(block)) + block[:size % len(block)]


def make_fixture():
    if os.path.exists(ROOT): shutil.rmtree(ROOT)
    os.makedirs(ROOT, 0o700)
    rnd = random.Random(20261210)
    p = os.path.join(ROOT, 'Projects')
    for name, size in [('IMG_0412.jpg', 3_412_877), ('IMG_0413.jpg', 2_904_115), ('IMG_0415.jpg', 4_118_203),
                       ('IMG_0419.jpg', 3_770_486), ('IMG_0421.jpg', 2_455_090)]:
        write(os.path.join(p, 'photos-2026', name), noise(rnd, size, b'\xff\xd8\xff\xe0'))
    for name, size in [('trip-2026.mp4', 9_437_184), ('screencast.webm', 6_291_456)]:
        write(os.path.join(p, 'videos', name), noise(rnd, size))
    for name, size in [('01-overture.flac', 2_621_440), ('02-interlude.flac', 1_835_008), ('03-finale.flac', 3_145_728)]:
        write(os.path.join(p, 'music', name), noise(rnd, size, b'fLaC'))
    for name, text in [('index.html', '<!doctype html>\n<title>FileCat demo</title>\n<h1>Hello</h1>\n'),
                       ('styles.css', 'body { font: 16px/1.5 system-ui; margin: 2rem; }\n'),
                       ('app.js', 'console.log("demo");\n')]:
        write(os.path.join(p, 'website', name), text.encode() * 40)
    write(os.path.join(p, 'website', 'assets', 'logo.svg'), b'<svg xmlns="http://www.w3.org/2000/svg"/>\n' * 30)
    for topic in ['ideas', 'meeting-2026-11-03', 'reading-list', 'todo']:
        write(os.path.join(p, 'notes', topic + '.md'), ('# ' + topic + '\n\n' + '- item\n' * 60).encode())
    write(os.path.join(p, 'datasets', 'measurements.csv'),
          ''.join(f'{i},{rnd.random():.6f},{rnd.random():.6f}\n' for i in range(180_000)).encode())
    write(os.path.join(p, 'datasets', 'sensor-dump.bin'), noise(rnd, 1_500_000))
    notes = ['# Release notes', '', 'This demo folder holds synthetic files for screenshots.', '', '## What changed', '']
    notes += [f'- Item {i}: the review shows where each file goes before anything starts.' for i in range(1, 25)]
    notes += ['', '## Checks', '', 'Every copy is a job with a journal; Undo works where the provider allows it.', '']
    write(os.path.join(p, 'release-notes.md'), ('\n'.join(notes) + '\n').encode())
    write(os.path.join(p, 'build.log'), ''.join(f'[{i:05d}] step {i % 17} ok\n' for i in range(9000)).encode())
    write(os.path.join(p, 'report-q3.pdf'), noise(rnd, 250_000, b'%PDF-1.7\n'))
    write(os.path.join(p, 'budget-2027.ods'), noise(rnd, 61_000, b'PK\x03\x04'))
    write(os.path.join(p, 'slides.odp'), noise(rnd, 1_210_000, b'PK\x03\x04'))
    write(os.path.join(p, 'requirements.txt'), b'pyte==0.8.2\nwcwidth==0.9.5\n')
    write(os.path.join(p, 'todo.txt'), b'- check the copy review\n- export the disk usage report\n')
    write(os.path.join(p, 'install.sh'), b'#!/bin/sh\necho install\n')
    os.chmod(os.path.join(p, 'install.sh'), 0o755)
    write(os.path.join(p, '.env.example'), b'API_URL=https://example.invalid\n')
    with zipfile.ZipFile(os.path.join(p, 'website-export.zip'), 'w', zipfile.ZIP_DEFLATED) as z:
        for folder, _, names in os.walk(os.path.join(p, 'website')):
            for n in names: z.write(os.path.join(folder, n), os.path.relpath(os.path.join(folder, n), p))
    with tarfile.open(os.path.join(p, 'notes-backup.tar.gz'), 'w:gz') as t: t.add(os.path.join(p, 'notes'), 'notes')
    os.symlink('notes', os.path.join(p, 'notes-link'))
    a = os.path.join(ROOT, 'Backup')
    write(os.path.join(a, '2024', 'summary.txt'), b'2024 summary\n' * 180)
    write(os.path.join(a, '2025', 'summary.txt'), b'2025 summary\n' * 200)
    write(os.path.join(a, 'old-photos', 'IMG_0001.jpg'), noise(rnd, 900_000, b'\xff\xd8\xff\xe0'))
    write(os.path.join(a, 'phone-export', 'contacts.vcf'), b'BEGIN:VCARD\nEND:VCARD\n' * 50)
    write(os.path.join(a, 'README.txt'), b'Backups go here.\n')
    write(os.path.join(a, 'archive-2023.7z'), noise(rnd, 2_400_000, b"7z\xbc\xaf'\x1c"))
    write(os.path.join(a, 'sd-card.img'), bytes(4096) * 512)
    write(os.path.join(a, 'SHA256SUMS'), b'0' * 64 + b'  archive-2023.7z\n')
    os.makedirs(os.path.join(ROOT, 'home'), 0o700)
    # Fixed times, so listings read the same on every run.
    days = [(2026, 12, 8), (2026, 12, 3), (2026, 11, 27), (2026, 11, 14), (2026, 10, 30), (2026, 9, 21)]
    for folder, dirs, names in sorted(os.walk(ROOT), reverse=True):
        for i, n in enumerate(sorted(names + dirs)):
            path = os.path.join(folder, n)
            if path.startswith(os.path.join(ROOT, 'home')): continue
            y, m, dd = days[(len(n) + i) % len(days)]
            stamp = time.mktime((y, m, dd, 9 + (len(n) * 7) % 10, (len(n) * 13) % 60, 0, 0, 0, -1))
            os.utime(path, (stamp, stamp), follow_symlinks=False)


class Session:
    def __init__(self, argv, env):
        self.screen = pyte.Screen(args.cols, args.rows)
        self.stream = pyte.ByteStream(self.screen)
        self.pid, self.master = pty.fork()
        if self.pid == 0:
            os.chdir(os.path.join(ROOT, 'Projects'))
            os.execve(argv[0], argv, env)
        fcntl.ioctl(self.master, termios.TIOCSWINSZ, struct.pack('HHHH', args.rows, args.cols, 0, 0))

    def answer(self, chunk):
        replies = []
        if b'\x1b[6n' in chunk:
            replies.append(f'\x1b[{self.screen.cursor.y + 1};{self.screen.cursor.x + 1}R'.encode())
        if b'\x1b[0c' in chunk or b'\x1b[c' in chunk: replies.append(b'\x1b[?62;22c')
        if b'\x1b[?7$p' in chunk: replies.append(b'\x1b[?7;1$y')
        if b'\x1b[?2027$p' in chunk: replies.append(b'\x1b[?2027;0$y')
        if b'\x1b]10;?' in chunk: replies.append(b'\x1b]10;' + FG.encode() + b'\x1b\\')
        if b'\x1b]11;?' in chunk: replies.append(b'\x1b]11;' + BG.encode() + b'\x1b\\')
        for reply in replies: os.write(self.master, reply)

    def pump(self, seconds):
        end = time.time() + seconds
        while time.time() < end:
            ready, _, _ = select.select([self.master], [], [], 0.05)
            if not ready: continue
            try: chunk = os.read(self.master, 65536)
            except OSError: return
            if not chunk: return
            self.stream.feed(chunk)
            self.answer(chunk)

    def text(self): return '\n'.join(self.screen.display)

    def wait(self, fragment, timeout=20):
        end = time.time() + timeout
        while time.time() < end:
            self.pump(0.1)
            if fragment in self.text(): return True
        print('TIMEOUT waiting for', repr(fragment)); print(self.text())
        return False

    def send(self, *keys, pause=0.3):
        for key in keys:
            os.write(self.master, KEYS.get(key, key.encode() if isinstance(key, str) else key))
            self.pump(pause)

    def dump(self, name):
        self.pump(0.8)
        rows = []
        for y in range(self.screen.lines):
            line = self.screen.buffer[y]
            row = []
            for x in range(self.screen.columns):
                ch = line[x]
                row.append([ch.data, ch.fg, ch.bg, int(ch.bold), int(ch.italics), int(ch.underscore), int(ch.reverse)])
            rows.append(row)
        record = {'cols': self.screen.columns, 'rows': self.screen.lines,
                  'cursor': [self.screen.cursor.x, self.screen.cursor.y, int(not self.screen.cursor.hidden)], 'cells': rows}
        with open(os.path.join(args.out, name + '.json'), 'w', encoding='utf-8') as f: json.dump(record, f)
        with open(os.path.join(args.out, name + '.txt'), 'w', encoding='utf-8') as f: f.write(self.text() + '\n')
        print('dumped', name)


make_fixture()
os.makedirs(args.out, exist_ok=True)
LS_COLORS = subprocess.run(['dircolors', '-b'], capture_output=True, text=True, check=True).stdout.split("'")[1]
env = {'HOME': os.path.join(ROOT, 'home'), 'TERM': 'xterm-256color', 'PATH': '/usr/bin:/bin', 'LANG': 'C.UTF-8',
       'LS_COLORS': LS_COLORS, 'USER': 'demo', 'LOGNAME': 'demo', 'SHELL': '/bin/bash', 'FILECAT_UI_LANGUAGE': 'en'}
s = Session([args.command, '--left', os.path.join(ROOT, 'Projects'), '--right', os.path.join(ROOT, 'Backup')], env)
ok = s.wait('ACTIVE', 40)
s.pump(1.5)


def back_to_panels():
    for _ in range(3):
        if 'ACTIVE L' in s.text() and 'marked' in s.text(): return
        s.send('esc', pause=0.6)
    s.wait('ACTIVE L', 10)


def show(label):
    print('=====', label); print(s.text())


def focus(name):
    s.send('home', pause=0.2)
    for _ in range(40):
        if '>  ' + name in s.text() or '> ' + name in s.text(): return True
        s.send('down', pause=0.12)
    return False


# 1. Panels: two files marked (Space marks and moves on), the cursor on the release notes.
focus('build.log')
s.send('space', pause=0.4)
focus('report-q3.pdf')
s.send('space', pause=0.4)
focus('release-notes.md')
s.dump('01-panels')
# 2. The copy review of the marked files.
s.send('f5')
s.wait('F8 Start', 15)
s.dump('02-copy-review')
back_to_panels()
# 3. The viewer on the release notes.
focus('release-notes.md')
s.send('f3')
s.wait('Release notes', 15)
s.dump('03-viewer')
back_to_panels()
# 4. Disk usage of the Projects folder.
s.send('d')
s.pump(4)
s.dump('04-disk-usage')
back_to_panels()
# 5. Help.
s.send('f1')
s.pump(1.5)
s.dump('05-help')
back_to_panels()
# 6. The Actions menu, filtered.
s.send('c')
s.pump(1)
s.send('c', 'o', 'p', 'y', pause=0.3)
s.dump('06-actions')
back_to_panels()
# 7. Copy the marked files, then Operations.
s.send('f5')
if s.wait('F8 Start', 15):
    s.send('f8')
    s.pump(4)
s.send('f12')
s.pump(2)
s.dump('07-operations')
back_to_panels()
show('panels at the end')
s.send('f10')
s.pump(2)
try:
    os.kill(s.pid, 9)
except ProcessLookupError:
    pass
if not args.keep: shutil.rmtree(ROOT, ignore_errors=True)
print('started' if ok else 'did not start')
