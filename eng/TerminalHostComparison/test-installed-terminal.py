#!/usr/bin/env python3
"""Drive an installed filecat-tui under a real PTY with a disposable HOME and fixtures.

Checks copied bytes and the copy job's journal, Trash and its Undo, a typed permanent deletion, exit and terminal
restoration, refusal next to an uncoordinated FileCat, two cooperating sessions, and which native libraries outside
the payload the process maps. Needs the machine launch guard provisioned and pyte (FILECAT_PYTE_PATH or installed).

    test-installed-terminal.py COMMAND [--state default|data] [--modules FILE]

--state default keeps FileCat's state in the disposable HOME's usual folders; data passes a private --data folder.
"""
import argparse, fcntl, json, os, pty, select, shutil, struct, subprocess, sys, tempfile, termios, time

parser = argparse.ArgumentParser()
parser.add_argument('command')
parser.add_argument('--state', choices=['default', 'data'], default='default')
parser.add_argument('--modules', help='write the native libraries mapped from outside the payload to this file')
parser.add_argument('--keep', action='store_true', help='keep the disposable root for inspection')
parser.add_argument('--home', help='use (and keep) this HOME, so state carries over between runs, as across an upgrade')
args = parser.parse_args()
if os.environ.get('FILECAT_PYTE_PATH'): sys.path.insert(0, os.environ['FILECAT_PYTE_PATH'])
import pyte  # noqa: E402

COMMAND = args.command
PAYLOAD = os.path.dirname(os.path.realpath(COMMAND))
KEYS = {'down': b'\x1bOB', 'up': b'\x1bOA', 'end': b'\x1bOF', 'home': b'\x1bOH', 'enter': b'\r', 'esc': b'\x1b',
        'tab': b'\t', 'f5': b'\x1b[15~', 'f8': b'\x1b[19~', 'shift-f8': b'\x1b[19;2~', 'f10': b'\x1b[21~'}
root = tempfile.mkdtemp(prefix='filecat-installed-', dir='/tmp')
os.chmod(root, 0o700)
home, data, left, right = (os.path.join(root, n) for n in ('home', 'data', 'left', 'right'))
for d in (home, data, left, right): os.mkdir(d, 0o700)
if args.home:
    home = os.path.abspath(args.home)
    os.makedirs(home, 0o700, exist_ok=True)
env = {'HOME': home, 'TERM': 'xterm-256color', 'PATH': '/usr/bin:/bin', 'LANG': 'C.UTF-8',
       'FILECAT_UI_LANGUAGE': 'en'}
ok = True

def check(name, condition, detail=''):
    global ok
    print(('PASS ' if condition else 'FAIL ') + name + (f' ({detail})' if detail and not condition else ''))
    ok &= bool(condition)

class Session:
    def __init__(self, extra, home_dir, data_dir):
        """A session whose HOME is home_dir; with --state data its state goes to the private data_dir instead."""
        self.screen = pyte.Screen(80, 24)
        self.stream = pyte.ByteStream(self.screen)
        self.raw = bytearray()
        argv = [COMMAND, *extra] + (['--data', data_dir] if args.state == 'data' else [])
        self.pid, self.master = pty.fork()
        if self.pid == 0:
            os.execve(COMMAND, argv, dict(env, HOME=home_dir))
        fcntl.ioctl(self.master, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))

    def pump(self, seconds):
        end = time.time() + seconds
        while time.time() < end:
            ready, _, _ = select.select([self.master], [], [], 0.05)
            if not ready: continue
            try: chunk = os.read(self.master, 65536)
            except OSError: return
            if not chunk: return
            self.raw.extend(chunk)
            if b'\x1b[6n' in chunk: os.write(self.master, b'\x1b[1;1R')
            self.stream.feed(chunk)

    def text(self): return '\n'.join(self.screen.display)

    def wait(self, fragment, timeout=20):
        end = time.time() + timeout
        while time.time() < end:
            self.pump(0.1)
            if fragment in self.text(): return True
        print('---- TIMEOUT waiting for', repr(fragment)); print(self.text())
        return False

    def send(self, *keys):
        for key in keys:
            os.write(self.master, KEYS.get(key, key) if isinstance(key, str) else key)
            self.pump(0.25)

    def until(self, predicate, timeout=20):
        end = time.time() + timeout
        while time.time() < end and not predicate(): self.pump(0.1)
        return predicate()

    def finish(self, timeout=20):
        end = time.time() + timeout
        while time.time() < end:
            self.pump(0.1)
            done, status = os.waitpid(self.pid, os.WNOHANG)
            if done: return status
        os.kill(self.pid, 9)
        return os.waitpid(self.pid, 0)[1]

def journal_records():
    """Every job journal (job-*.fcj, lines of '<crc32 hex> <json>') under the disposable root, as record lists."""
    found = []
    walked = [root] + ([home] if not home.startswith(root + '/') else [])
    for folder, _, names in (entry for top in walked for entry in os.walk(top)):
        for name in names:
            if not (name.startswith('job-') and name.endswith('.fcj')): continue
            try:
                with open(os.path.join(folder, name), 'rb') as f:
                    lines = [line for line in f.read().decode('utf-8').splitlines() if line.strip()]
                records = [json.loads(line.partition(' ')[2]) for line in lines]
            except (OSError, ValueError, UnicodeDecodeError): continue
            if records and all(isinstance(r, dict) and 't' in r for r in records): found.append(records)
    return found

def native_modules(pid):
    libraries = set()
    if sys.platform == 'darwin':
        # macOS has no /proc maps. lsof lists mapped txt/mem files, and file(1) selects Mach-O images; shared-cache
        # represented by dyld rather than individual paths, so this is a loaded-file receipt, not a full cache audit.
        result = subprocess.run(['/usr/sbin/lsof', '-a', '-Fn', '-p', str(pid), '-d', 'txt,mem'],
                                check=True, capture_output=True, text=True)
        for line in result.stdout.splitlines():
            if line.startswith('n/') and not line[1:].startswith(PAYLOAD + '/'):
                path = line[1:]
                kind = subprocess.run(['/usr/bin/file', '-b', path], capture_output=True, text=True)
                if kind.returncode == 0 and 'Mach-O' in kind.stdout:
                    libraries.add(path)
    else:
        with open(f'/proc/{pid}/maps') as maps:
            for line in maps:
                parts = line.split(None, 5)
                if len(parts) == 6 and parts[5].startswith('/') and '.so' in os.path.basename(parts[5]):
                    path = parts[5].strip()
                    if not path.startswith(PAYLOAD + '/'): libraries.add(path)
    return sorted(libraries)

with open(os.path.join(left, 'a.bin'), 'wb') as f: f.write(b'A\x00a')
with open(os.path.join(left, 'trash-me.txt'), 'wb') as f: f.write(b'trash')
os.mkdir(os.path.join(left, 'docs'))
with open(os.path.join(left, 'docs', 'x.txt'), 'wb') as f: f.write(b'12345')

# 1. The daily workflow: copy, Trash, Undo, permanent deletion, exit.
s = Session(['--left', left, '--right', right], home, data)
check('starts with panels', s.wait('ACTIVE'))
# X10 mouse reports (ESC [ M and three bytes) from a terminal without SGR mouse support never become keys: pointer motion
# whose bytes spell C (the Actions menu, whose own title line also says ACTIVE), F (Find files) and ] (history forward)
# leaves the panels as they were.
s.send(b'\x1b[MCF*', b'\x1b[MC]*', b'\x1b[M#F*')
s.pump(0.5)
check('X10 mouse reports are not typed',
      all(mark not in s.text() for mark in ('FIND FILES', 'No next location', '/ ACTIONS', 'Filter >')) and 'ACTIVE L' in s.text())
s.send('home', 'down', 'down')
check('focus a.bin', s.wait('a.bin'))
s.send('f5')
check('copy review', s.wait('F8 Start'))
s.send('f8')
copied = os.path.join(right, 'a.bin')
check('copied bytes', s.until(lambda: os.path.exists(copied)) and open(copied, 'rb').read() == b'A\x00a')
s.pump(1)
# This run's copy: a kept HOME can hold journals of earlier runs, whose destinations were other disposable folders.
copies = [r for r in journal_records() if r[0].get('t') == 'begin' and 'Copy' in str(r[0].get('kind'))
          and right in json.dumps(r)]
ended = [r for r in copies if r[-1].get('t') == 'end']
check('one copy journal ended Completed', len(copies) == 1 and len(ended) == 1 and ended[0][-1].get('state') == 'Completed',
      json.dumps(copies)[:400])
check('copy journal recorded the write', any(rec.get('t') in ('fill', 'done') for rec in (copies[0] if copies else [])))
s.send('end', 'f8')
check('trash review', s.wait('MOVE TO TRASH') and s.wait('Ready.'))
s.send('enter')
trashed = (os.path.join(home, '.Trash', 'trash-me.txt') if sys.platform == 'darwin'
           else os.path.join(home, '.local', 'share', 'Trash', 'files', 'trash-me.txt'))
check('trashed into the disposable home', s.until(lambda: os.path.exists(trashed)) and not os.path.exists(os.path.join(left, 'trash-me.txt')))
s.send(b'\x1a')
check('undo review', s.wait('UNDO') and s.wait('restore from the Trash'))
s.send('enter')
check('undo restored the file', s.until(lambda: os.path.exists(os.path.join(left, 'trash-me.txt'))) and not os.path.exists(trashed))
s.pump(1)
s.send('home', 'down', 'shift-f8')
check('permanent review', s.wait('DELETE PERMANENTLY') and s.wait('In folders: 1 file, 0 folders, 0 links; 5 B in all files.'))
s.send('enter')
s.pump(0.5)
check('not deleted without the typed word', os.path.isdir(os.path.join(left, 'docs')))
s.send(b'delete')
check('confirmation typed', s.wait('> delete'))
s.send('enter')
check('folder deleted', s.until(lambda: not os.path.exists(os.path.join(left, 'docs'))))
s.pump(1)
modules = native_modules(s.pid)
s.send('f10')
status = s.finish()
check('exit 0', os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
check('keyboard mode restored', s.raw.rfind(b'\x1b[?1l') > s.raw.rfind(b'\x1b[?1h'))
check('alternate screen left', s.raw.rfind(b'\x1b[?1049l') > s.raw.rfind(b'\x1b[?1049h'))
print('native libraries outside the payload:', ' '.join(modules))
if args.modules:
    with open(args.modules, 'w') as f: f.write('\n'.join(modules) + '\n')

# 2. A FileCat-named process that does not take the guard refuses startup before any state write.
refusal_home, refusal_data = os.path.join(root, 'refusal-home'), os.path.join(root, 'refusal-data')
for d in (refusal_home, refusal_data): os.mkdir(d, 0o700)
fake = os.path.join(root, 'FileCat')
if sys.platform == 'darwin':
    # macOS kills an Apple system executable copied to a new path. Build a harmless process under the name the paired
    # census recognizes, then sign that executable ad hoc as Apple silicon requires.
    source = os.path.join(root, 'legacy.c')
    with open(source, 'w') as f: f.write('#include <unistd.h>\nint main(void) { sleep(60); return 0; }\n')
    developer = subprocess.check_output(['/usr/bin/xcode-select', '-p'], text=True).strip()
    compiler = os.path.join(developer, 'Toolchains', 'XcodeDefault.xctoolchain', 'usr', 'bin', 'clang')
    sdk = os.path.join(developer, 'Platforms', 'MacOSX.platform', 'Developer', 'SDKs', 'MacOSX.sdk')
    subprocess.run([compiler, '-isysroot', sdk, '-o', fake, source], check=True)
    subprocess.run(['/usr/bin/codesign', '--force', '--sign', '-', fake], check=True, capture_output=True)
else:
    shutil.copy('/bin/sleep', fake)
    os.chmod(fake, 0o700)
legacy = subprocess.Popen([fake, '60'])
try:
    refused = Session(['--left', left, '--right', left], refusal_home, refusal_data)
    refused.pump(3)
    status = refused.finish()
    check('uncoordinated FileCat refuses startup', os.WIFEXITED(status) and os.WEXITSTATUS(status) == 65 and
          b'Another FileCat process is running' in refused.raw, refused.raw[-300:].decode('utf-8', 'replace'))
    check('no state written on refusal', os.listdir(refusal_home) == [] and os.listdir(refusal_data) == [])
finally:
    legacy.kill(); legacy.wait()

# 3. Two installed sessions with separate state share the guard.
peer_roots = [(os.path.join(root, n + '-home'), os.path.join(root, n + '-data')) for n in ('peer-a', 'peer-b')]
for pair in peer_roots:
    for d in pair: os.mkdir(d, 0o700)
peers = [Session(['--left', left, '--right', left], h, d) for h, d in peer_roots]
check('two cooperating sessions start', all(p.wait('ACTIVE') for p in peers))
for p in peers: os.write(p.master, KEYS['f10'])
check('both exit 0', all(os.WIFEXITED(st) and os.WEXITSTATUS(st) == 0 for st in [p.finish() for p in peers]))

if args.keep: print('kept', root)
else: shutil.rmtree(root)
print('RESULT', 'PASS' if ok else 'FAIL')
sys.exit(0 if ok else 1)
