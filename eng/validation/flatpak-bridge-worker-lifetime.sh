#!/bin/bash
set -euo pipefail
install -d -m 700 -o fcqa -g fcqa /run/user/1000
log=/root/fcqa/worker-probe.log
runuser -u fcqa -- env -i HOME=/home/fcqa USER=fcqa LOGNAME=fcqa \
  PATH=/usr/bin:/bin XDG_RUNTIME_DIR=/run/user/1000 \
  dbus-run-session -- timeout 20s flatpak run --system \
  --filesystem=/run/filecat/bridge-v1.sock \
  org.filecat.QABridgeProbe --fork-worker > "$log" 2>&1 &
launcher=$!
for attempt in $(seq 1 100); do
  if grep -q '^worker=holding$' "$log" 2>/dev/null; then break; fi
  sleep .02
done
grep '^worker=holding$' "$log"
python3 - <<'PY'
import fcntl, os, time
for delay in (0, .2, .8, 2):
    time.sleep(delay)
    print('elapsed_extra', delay, flush=True)
    if delay == 0:
        print('all_host_locks', open('/proc/locks', encoding='ascii').read(), flush=True)
    for path in ('/run/lock/filecat-launch-v1.active',
                 '/run/user/1000/filecat-mutation-v1/.filecat-mutation-owner-v1.lock'):
        try:
            fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
            try:
                try:
                    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    result = 'busy'
                else:
                    result = 'free'
                    fcntl.flock(fd, fcntl.LOCK_UN)
                print(path, result, flush=True)
                facts = os.fstat(fd)
                identity = f'{os.major(facts.st_dev):02x}:{os.minor(facts.st_dev):02x}:{facts.st_ino}'
                for line in open('/proc/locks', encoding='ascii'):
                    if identity in line:
                        print('host_lock', line.strip(), flush=True)
            finally:
                os.close(fd)
        except FileNotFoundError:
            print(path, 'missing', flush=True)
PY
wait "$launcher" || true
for attempt in $(seq 1 100); do
  if grep -q '^worker=retiring$' "$log"; then break; fi
  sleep .05
done
grep '^worker=retiring$' "$log"
python3 - <<'PY'
import fcntl, os
for path in ('/run/lock/filecat-launch-v1.active',
             '/run/user/1000/filecat-mutation-v1/.filecat-mutation-owner-v1.lock'):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        print(path, 'free_after_retirement')
        fcntl.flock(fd, fcntl.LOCK_UN)
    finally:
        os.close(fd)
PY
cat "$log"
