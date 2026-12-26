#!/usr/bin/env python3
"""Drive an installed filecat-tui's inspection and archive workflows with real key sequences over a PTY.

The session tests call the terminal session directly; this sends what a terminal sends (xterm escape sequences for
Alt+F7, Ctrl+F10 and the F keys, ESC-prefixed Alt+letters, bracketed paste) through Terminal.Gui's input parser, and
checks screens and the resulting files: Find files, Checksums with a pasted value, Compare directories, Bulk rename,
and a .tar.gz browsed, read and extracted. Needs the machine launch guard and pyte (FILECAT_PYTE_PATH or installed).

    test-installed-workflows.py COMMAND [--ssh USER@HOST] [--ssh-key KEY] [--ssh-port PORT] [--tmux]

With --ssh the command runs through `ssh -tt` to that host, normally this same machine, so keys and screens cross a PTY
that sshd allocates. The fixtures and the checks stay local; HOME and TERM are passed with env(1). With --tmux the command
runs in a private tmux server (its own socket, no status line) and the client detaches and reattaches once mid-way.
"""
import argparse, fcntl, gzip, hashlib, io, os, pty, select, shlex, shutil, struct, subprocess, sys, tarfile, tempfile, termios, time

if os.environ.get('FILECAT_PYTE_PATH'): sys.path.insert(0, os.environ['FILECAT_PYTE_PATH'])
import pyte  # noqa: E402

parser = argparse.ArgumentParser()
parser.add_argument('command')
parser.add_argument('--ssh', help='run the command through ssh -tt to this destination (user@host)')
parser.add_argument('--ssh-key')
parser.add_argument('--ssh-port', default='22')
parser.add_argument('--tmux', action='store_true', help='run inside a private tmux server and detach/reattach once')
args = parser.parse_args()
COMMAND = args.command
ESC = '\x1b'
KEYS = {
    'up': ESC + 'OA', 'down': ESC + 'OB', 'home': ESC + 'OH', 'end': ESC + 'OF', 'enter': '\r', 'tab': '\t',
    'space': ' ', 'back': '\x7f', 'ctrl-a': '\x01', 'ctrl-u': '\x15',
    'f3': ESC + 'OR', 'f5': ESC + '[15~', 'f7': ESC + '[18~', 'f10': ESC + '[21~', 'alt-f7': ESC + '[18;3~', 'ctrl-f10': ESC + '[21;5~',
    'alt-a': ESC + 'a', 'esc': ESC,
}
root = tempfile.mkdtemp(prefix='filecat-workflows-', dir='/tmp')
os.chmod(root, 0o700)
home, left, right = (os.path.join(root, n) for n in ('home', 'left', 'right'))
for d in (home, left, right): os.mkdir(d, 0o700)
env = {'HOME': home, 'TERM': 'xterm-256color', 'PATH': '/usr/bin:/bin', 'LANG': 'C.UTF-8',
       'FILECAT_UI_LANGUAGE': 'en'}
ok = True

def check(name, condition, detail=''):
    global ok
    print(('PASS ' if condition else 'FAIL ') + name + (f' ({detail})' if detail and not condition else ''))
    ok &= bool(condition)

def write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'wb') as f: f.write(data)

# Fixtures: logs to find, a file to hash, a pair of folders to compare, names to rename and an archive.
write(os.path.join(left, 'logs', 'app.log'), b'ok\nerror: disk full\n')
write(os.path.join(left, 'logs', 'old', 'app.1.log'), b'fine\n')
write(os.path.join(left, 'abc.txt'), b'abc')
write(os.path.join(left, 'only-left.txt'), b'L')
write(os.path.join(right, 'abc.txt'), b'abd')
# Same size and time: only a content comparison (not chosen here) would tell the abc.txt pair apart.
for side in (left, right): os.utime(os.path.join(side, 'abc.txt'), (1_780_000_000, 1_780_000_000))
member = b'archived member bytes\n'
buffer = io.BytesIO()
with tarfile.open(fileobj=buffer, mode='w') as tar:
    info = tarfile.TarInfo('inside/member.txt'); info.size = len(member); tar.addfile(info, io.BytesIO(member))
write(os.path.join(left, 'bundle.tar.gz'), gzip.compress(buffer.getvalue()))

screen = pyte.Screen(100, 30)
stream = pyte.ByteStream(screen)
app = [COMMAND, '--left', left, '--right', right]
if sys.platform == 'darwin':
    # .NET finds ~/Library/Application Support from the account itself, not from HOME, so a disposable HOME does not
    # keep a macOS session's journals out of the account's real FileCat folder: give it a private data root.
    data = os.path.join(root, 'data')
    os.mkdir(data, 0o700)
    app += ['--data', data]
TMUX = ['/usr/bin/tmux', '-L', 'filecat-test-' + os.path.basename(root), '-f', '/dev/null']
if args.tmux:
    inner = ' '.join(shlex.quote(part) for part in ['env', 'HOME=' + home, 'LANG=C.UTF-8', 'PATH=/usr/bin:/bin',
                                                    'FILECAT_UI_LANGUAGE=en'] + app)
    spawn_env = dict(os.environ, TERM='xterm-256color')
    subprocess.run(TMUX + ['new-session', '-d', '-s', 'fc', '-x', '100', '-y', '30', inner], env=spawn_env, check=True)
    subprocess.run(TMUX + ['set-option', '-g', 'status', 'off'], env=spawn_env, check=True)
    argv = TMUX + ['attach-session', '-t', 'fc']
elif args.ssh:
    known = os.path.join(root, 'known_hosts')
    argv = ['/usr/bin/ssh', '-tt', '-p', args.ssh_port, '-o', 'BatchMode=yes', '-o', 'UserKnownHostsFile=' + known,
            '-o', 'StrictHostKeyChecking=accept-new', '-o', 'LogLevel=ERROR']
    if args.ssh_key: argv += ['-i', args.ssh_key]
    argv += [args.ssh, 'env', 'HOME=' + home, 'TERM=xterm-256color', 'LANG=C.UTF-8', 'PATH=/usr/bin:/bin',
             'FILECAT_UI_LANGUAGE=en'] + app
    spawn_env = dict(os.environ, TERM='xterm-256color')
else:
    argv, spawn_env = app, env
def spawn(command):
    child, fd = pty.fork()
    if child == 0:
        # The size is set on the child's own terminal before exec, so ssh sends it with its PTY request.
        fcntl.ioctl(0, termios.TIOCSWINSZ, struct.pack('HHHH', 30, 100, 0, 0))
        os.execve(command[0], command, spawn_env)
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack('HHHH', 30, 100, 0, 0))
    return child, fd


pid, master = spawn(argv)
raw = bytearray()

def pump(seconds):
    end = time.time() + seconds
    while time.time() < end:
        ready, _, _ = select.select([master], [], [], 0.05)
        if not ready: continue
        try: chunk = os.read(master, 65536)
        except OSError: return
        if not chunk: return
        raw.extend(chunk)
        if b'\x1b[6n' in chunk: os.write(master, b'\x1b[1;1R')
        stream.feed(chunk)

def text(): return '\n'.join(screen.display)

def wait(fragment, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        pump(0.1)
        if fragment in text(): return True
    print('---- TIMEOUT waiting for', repr(fragment)); print(text())
    return False

def wait_message(fragment, timeout=20):
    """Like wait, for a message the panels word-wrap onto up to three rows: the rows' words are joined first."""
    end = time.time() + timeout
    while time.time() < end:
        pump(0.1)
        if fragment in ' '.join(text().split()): return True
    print('---- TIMEOUT waiting for the message', repr(fragment)); print(text())
    return False

def send(*keys, settle=0.3):
    for key in keys:
        os.write(master, KEYS.get(key, key).encode())
        pump(settle)

def paste(value):
    # Bracketed paste, as terminals send pasted text to applications that enable it.
    os.write(master, (ESC + '[200~' + value + ESC + '[201~').encode())
    pump(0.4)

check('starts with panels', wait('ACTIVE'))

# Find files: Alt+F7, a mask, Enter; Enter on a result opens its folder.
send('alt-f7')
check('Alt+F7 opens Find files', wait('FIND FILES'))
send('ctrl-u'); send(*'*.log', settle=0.05); send('enter')
check('Find streams two .log matches', wait('2 found') and wait('Done'))
send('enter')
check('Enter opens the result folder', wait('Found'))
if args.tmux:
    # Detach the only client (C-b d) and attach again: the session and its screen are still there.
    os.write(master, b'\x02d')
    end = time.time() + 10
    while time.time() < end and os.waitpid(pid, os.WNOHANG)[0] == 0: pump(0.1)
    os.close(master)
    screen.reset()
    pid, master = spawn(TMUX + ['attach-session', '-t', 'fc'])
    check('tmux reattach shows the same session', wait('Found'))
send('back')
pump(0.5)

# Checksums: focus abc.txt, H, paste its SHA-256, Alt+A for every kind.
send('home', 'down', 'down')
check('abc.txt focused', wait('abc.txt'))
send('h')  # a plain key: uppercase would arrive with Shift
check('H hashes SHA-256', wait('ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'))
paste('ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad')
check('a pasted value MATCHES', wait('MATCH'))
send('alt-a')
check('Alt+A adds MD5', wait('900150983cd24fb0d6963f7d28e17f72'))
send('esc')
pump(0.6)

# Compare directories with Ctrl+F10: only-left.txt is one-sided; abc.txt matches by name, size and time.
send('ctrl-f10')
check('Ctrl+F10 opens Compare', wait('COMPARE DIRECTORIES'))
send('enter')
# logs/, bundle.tar.gz and only-left.txt exist on the left only; abc.txt has the same size and time on both sides. The
# result says what happened (M-38) and wraps onto a second row at this width.
check('Compare marks the one-sided items',
      wait_message('Compare finished: 3 differences marked: 0 differ, 3 left only, 0 right only; 1 same'))

# Bulk rename of only-left.txt: u unmarks everything, Space marks the last row, m, a new name, Enter.
send('u')
check('u unmarks everything', wait('Left 0 marked'))
send('end', 'space')
check('only-left.txt marked', wait('Left 1 marked'))
send('m')
check('M opens Bulk rename', wait('BULK RENAME'))
send('ctrl-u'); send(*'renamed', settle=0.05)
check('preview shows the new name', wait('renamed.txt'))
send('enter')
end = time.time() + 20
while time.time() < end and not os.path.exists(os.path.join(left, 'renamed.txt')): pump(0.1)
check('bulk rename renamed the file on disk', os.path.exists(os.path.join(left, 'renamed.txt')) and
      not os.path.exists(os.path.join(left, 'only-left.txt')))

# Archives: open bundle.tar.gz, read a member, extract it to the right panel.
send('home')
pump(0.3)
for _ in range(10):
    if '>  bundle.tar.gz' in text(): break
    send('down')
check('bundle.tar.gz focused', '>  bundle.tar.gz' in text())
send('enter')
check('Enter opens the archive', wait('inside/'))
send('home', 'down', 'enter')
check('a folder inside the archive opens', wait('member.txt'))
send('end', 'f3')
check('F3 reads the member', wait('archived member bytes'))
send('esc')
pump(0.6)
send('f5')
check('F5 reviews an extraction', wait('EXTRACT') and wait('Ready.'))
send('enter')
target = os.path.join(right, 'member.txt')
end = time.time() + 20
while time.time() < end and not os.path.exists(target): pump(0.1)
check('extracted bytes match', os.path.exists(target) and open(target, 'rb').read() == member)
send('back', 'back')
check('Backspace returns to the folder', wait('>  bundle.tar.gz'))

# Legacy CSI keys (urxvt Home and End, rxvt and PuTTY Shift+F3, codes no terminal maps) are decoded or ignored: the
# pinned toolkit used to fail on them and end the session (UX review finding C2).
for sequence in ('\x1b[7~', '\x1b[8~', '\x1b[25~', '\x1b[42~', '\x1b[99~'):
    os.write(master, sequence.encode())
    pump(0.3)
send('esc')
pump(0.4)
check('legacy CSI keys leave the session running', os.waitpid(pid, os.WNOHANG)[0] == 0 and wait('ACTIVE'))

# F7 with punctuation, edited mid-line: every character types itself (C1: '-' used to act as Enter), Home moves the
# cursor, and the folder appears with the exact name.
send('f7')
check('F7 opens the create review', wait('CREATE'))
send(*'a-b;c(1),d', settle=0.05)
send('home')
send('X')
punctuated = os.path.join(left, 'Xa-b;c(1),d')
check('the typed name is shown whole', wait('Xa-b;c(1),d'))
send('enter')
end = time.time() + 20
while time.time() < end and not os.path.isdir(punctuated): pump(0.1)
check('the folder exists with the exact punctuated name', os.path.isdir(punctuated) and
      sorted(os.listdir(left)).count('Xa-b;c(1),d') == 1 and not os.path.exists(os.path.join(left, 'a')))

send('f10')
status = None
end = time.time() + 20
while time.time() < end:
    pump(0.1)
    done, status = os.waitpid(pid, os.WNOHANG)
    if done: break
if args.tmux:
    gone = subprocess.run(TMUX + ['has-session', '-t', 'fc'], env=spawn_env, capture_output=True).returncode != 0
    check('the tmux session ended with the app', gone)
    subprocess.run(TMUX + ['kill-server'], env=spawn_env, capture_output=True)
else:
    check('exit 0', status is not None and os.WIFEXITED(status) and os.WEXITSTATUS(status) == 0)
    check('alternate screen left', raw.rfind(b'\x1b[?1049l') > raw.rfind(b'\x1b[?1049h'))
shutil.rmtree(root)
print('RESULT', 'PASS' if ok else 'FAIL')
sys.exit(0 if ok else 1)
