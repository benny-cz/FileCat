"""Check a trust sandbox run (Start-TrustSandbox.ps1).

Every stage must have completed, and for every cabinet the guard's answer must agree with Windows' own (or the guard
declined, claiming none; declines are listed with Windows' answer). In the CAPI2 log of the test process:

- no chain is built without the guard's flag CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE before Windows is asked about a
  cabinet (the guard builds nothing with root auto update on);
- every chain Windows built for a cabinet the guard let it be asked about was built by the guard before: the same end
  certificate (its fileRef), requested usage, validation time (the current time, or the same time stamp's time),
  CERT_CHAIN_TIMESTAMP_TIME, and the same additional store as CAPI2 lists it. CAPI2 lists only the first certificates of
  a large additional store, with the number of the others (EventOverflow), so the guard's listing must be Windows'
  exactly: the same certificates in the same order and the same number of others.

And no stage changed the machine's stores (each stage's snapshot equals the one before it, from the snapshot after the
warm-up start of the test build), nor the standard user's (its stores listed before and after its pass are equal). The
fixtures' roots are in no root program's list, so this cannot show a root being added; it shows that the guard builds
what Windows builds.

The capture must be complete (V2-03 of the guard verification record): every stage's CAPI2 log present with events,
every start event of the test process's chain builds and WinVerifyTrust calls with its end, the bootstrap's wait for
them not timed out, Windows' call in the window of every row that asked it (every row of a cabinet or program stage,
the asked rows of the catalog stage), and Windows' chains in the window of every asked row where the guard built a
chain other than a bag's. Only the expected stages may be skipped (EXPECTED_SKIPS). A row of a stage of the guard alone
(class guard-only, V2-01 of the guard verification record) has no WinVerifyTrust event and only chain builds with the
guard's flag in its window.

Usage: check_trust_sandbox.py OUTPUT_FOLDER
Exit status 0 when every check holds; the report goes to standard output."""
import datetime
import glob
import json
import os
import sys
import xml.etree.ElementTree as ET

PROCESS = 'FileCat.Platform.Windows.Tests.exe'
DISABLE_AUTH_ROOT_AUTO_UPDATE = 0x100
TIMESTAMP_TIME = 0x200
CURRENT = datetime.timedelta(seconds=120)
# The guard's chains of a message's certificate bag (CERT_CHAIN_CACHE_END_CERT, the root auto update off and
# CERT_CHAIN_REVOCATION_CHECK_CACHE_ONLY), built with CERT_CHAIN_RETURN_LOWER_QUALITY_CONTEXTS like all its chains.
BAG_FLAGS = 0x105
LOWER_QUALITY = 0x80
# Stages the sandbox refuses (its administrator is denied the machine's My and TrustedPublisher; the standard user gets
# no certificate into its TrustedPublisher), skipped with their reason.
EXPECTED_SKIPS = {'s18-user-trustedpublisher-signer', 's22-machine-my-signer', 's23-machine-trustedpublisher-signer'}
NS = '{http://schemas.microsoft.com/win/2004/08/events/event}'


def when(text):
    # Round-trip UTC times carry up to seven fractional digits; Python keeps six.
    text = text.rstrip('Z')
    head, _, fraction = text.partition('.')
    return datetime.datetime.fromisoformat(head + '.' + (fraction + '000000')[:6])


def text(path):
    data = open(path, 'rb').read()
    return data.decode('utf-16') if data[:2] in (b'\xff\xfe', b'\xfe\xff') else data.decode('utf-8-sig', errors='replace')


def answers(path):
    rows = []
    for line in text(path).splitlines():
        parts = line.split('\t')
        if len(parts) < 6:
            continue
        asked = next((when(p[len('asked='):]) for p in parts[6:] if p.startswith('asked=')), None)
        rows.append({'start': when(parts[0]), 'cab': parts[1], 'class': parts[2], 'guard': parts[3], 'windows': parts[4],
                     'asked': asked})
    return rows


def operations(path):
    """The test process's CAPI2 events by kind (the UserData element's name), each a list of event times."""
    body = text(path)
    kinds = {}
    if not body.strip():
        return kinds
    for event in ET.fromstring('<Events>' + body + '</Events>'):
        data = event.find(f'{NS}UserData')
        if data is None or len(data) == 0:
            continue
        aux = data[0].find('{*}EventAuxInfo')
        if aux is None or aux.get('ProcessName') != PROCESS:
            continue
        kinds.setdefault(data[0].tag.split('}')[-1], []).append(
            when(event.find(f'{NS}System/{NS}TimeCreated').get('SystemTime')))
    return kinds


def chains(path):
    body = text(path)
    if not body.strip():
        return []
    events = []
    for event in ET.fromstring('<Events>' + body + '</Events>'):
        data = event.find(f'{NS}UserData')
        if data is None or len(data) == 0 or data[0].tag.split('}')[-1] != 'CertGetCertificateChain':
            continue
        op = data[0]
        aux = op.find('{*}EventAuxInfo')
        if aux is None or aux.get('ProcessName') != PROCESS:
            continue
        certificate = op.find('{*}Certificate')
        validation = op.find('{*}ValidationTime')
        events.append({
            'time': when(event.find(f'{NS}System/{NS}TimeCreated').get('SystemTime')),
            'flags': int(op.find('{*}Flags').get('value'), 16),
            'subject': certificate.get('subjectName'),
            'certificate': certificate.get('fileRef'),
            'usage': tuple(sorted(u.get('oid') for u in op.findall('{*}ExtendedKeyUsage/{*}Usage'))),
            'validation': when(validation.text) if validation is not None and validation.text else None,
            'additional': tuple(c.get('fileRef') for c in op.findall('{*}AdditionalStore/{*}Certificate')),
            'overflow': sum(int(o.get('objectCount') or 0) for o in op.findall('{*}AdditionalStore/{*}EventOverflow')),
        })
    return sorted(events, key=lambda e: e['time'])


def stamp_time(event):
    """The validation time of a build at a time stamp's time; None for one at the current time (no time given, or the
    time of the call itself)."""
    validation = event['validation']
    if validation is None or abs(validation - event['time']) < CURRENT:
        return None
    return validation.replace(microsecond=0)


def covers(guard, windows):
    return (guard['certificate'] == windows['certificate'] and guard['usage'] == windows['usage'] and
            stamp_time(guard) == stamp_time(windows) and
            (guard['flags'] & TIMESTAMP_TIME) == (windows['flags'] & TIMESTAMP_TIME) and
            guard['additional'] == windows['additional'] and guard['overflow'] == windows['overflow'])


def main(folder):
    failures = []
    status_path = os.path.join(folder, 'bootstrap-status.json')
    status = json.load(open(status_path, encoding='utf-8-sig')) if os.path.exists(status_path) else {'Status': 'missing'}
    print(f'bootstrap: {status.get("Status")} (stage {status.get("Stage")})')
    if status.get('Status') != 'PASS':
        failures.append('the bootstrap did not finish')
    started = {os.path.basename(path)[len('cabs-'):-len('.txt')] for path in glob.glob(os.path.join(folder, 'cabs-*.txt'))}
    answered = {os.path.basename(path)[len('answers-'):-len('.txt')] for path in glob.glob(os.path.join(folder, 'answers-*.txt'))}
    skipped_stages = {os.path.basename(path)[len('skipped-'):-len('.txt')] for path in glob.glob(os.path.join(folder, 'skipped-*.txt'))}
    for stage in sorted(started - answered - skipped_stages):
        failures.append(f'{stage}: started but neither answered nor skipped')
    for error in sorted(glob.glob(os.path.join(folder, 'as-user-error-*.txt'))):
        failures.append(f'{os.path.basename(error)}: {text(error).strip().splitlines()[0] if text(error).strip() else "empty"}')
    for skipped in sorted(glob.glob(os.path.join(folder, 'skipped-*.txt'))):
        stage = os.path.basename(skipped)[len("skipped-"):-len(".txt")]
        reason = text(skipped).strip().splitlines()[0] if text(skipped).strip() else 'no reason given'
        print(f'skipped {stage}: {reason}')
        if stage not in EXPECTED_SKIPS:
            failures.append(f'{stage}: skipped, which only {sorted(EXPECTED_SKIPS)} may be ({reason})')
    stages = []
    for stage_answers in sorted(glob.glob(os.path.join(folder, 'answers-*.txt'))):
        stage = os.path.basename(stage_answers)[len('answers-'):-len('.txt')]
        stages.append(stage)
        rows = answers(stage_answers)
        capi = os.path.join(folder, f'capi2-{stage}.xml')
        events = chains(capi) if os.path.exists(capi) else []
        kinds = operations(capi) if os.path.exists(capi) else {}
        if not kinds:
            failures.append(f'{stage}: the CAPI2 log is missing or holds no event of the test process')
        for start, end in (('CertGetCertificateChainStart', 'CertGetCertificateChain'), ('WinVerifyTrustStart', 'WinVerifyTrust')):
            if len(kinds.get(start, [])) != len(kinds.get(end, [])):
                failures.append(f'{stage}: {len(kinds.get(start, []))} {start} but {len(kinds.get(end, []))} {end} events')
        if os.path.exists(os.path.join(folder, f'capi2-incomplete-{stage}.txt')):
            failures.append(f'{stage}: the bootstrap saved the CAPI2 log before it was complete')
        trusts = kinds.get('WinVerifyTrust', [])
        counts = {}
        covered = 0
        for i, row in enumerate(rows):
            counts[row['class']] = counts.get(row['class'], 0) + 1
            if row['class'] == 'DIFF':
                failures.append(f'{stage} {row["cab"]}: {row["guard"]} {row["windows"]}')
            if row['class'] == 'declined':
                print(f'  declined {stage} {row["cab"]}: Windows {row["windows"]}')
            end = rows[i + 1]['start'] if i + 1 < len(rows) else datetime.datetime.max
            window = [e for e in events if row['start'] <= e['time'] < end]
            if row['class'] == 'guard-only':
                if any(row['start'] <= t < end for t in trusts):
                    failures.append(f'{stage} {row["cab"]}: Windows was asked in a stage of the guard alone')
                for e in window:
                    if not e['flags'] & DISABLE_AUTH_ROOT_AUTO_UPDATE:
                        failures.append(f'{stage} {row["cab"]}: {e["subject"]} built with flags {e["flags"]:X} by the guard alone')
                continue
            if row['asked'] is None:
                failures.append(f'{stage} {row["cab"]}: the answers line has no time of Windows\' call')
                continue
            # A cabinet or program stage asks Windows about every row; the catalog stage only about its asked rows.
            if ('catalogs' not in stage or row['class'] == 'asked') and not any(row['start'] <= t < end for t in trusts):
                failures.append(f'{stage} {row["cab"]}: Windows was asked, but its WinVerifyTrust event is not in the log')
            for e in window:
                if e['time'] < row['asked'] and not e['flags'] & DISABLE_AUTH_ROOT_AUTO_UPDATE:
                    failures.append(f'{stage} {row["cab"]}: {e["subject"]} built with flags {e["flags"]:X} before Windows '
                                    f'was asked')
            if row['class'] != 'asked':
                continue
            guarded = [e for e in window if e['time'] < row['asked'] and e['flags'] & DISABLE_AUTH_ROOT_AUTO_UPDATE]
            if any(e['flags'] & ~LOWER_QUALITY != BAG_FLAGS for e in guarded) and not any(
                    not e['flags'] & DISABLE_AUTH_ROOT_AUTO_UPDATE for e in window):
                failures.append(f'{stage} {row["cab"]}: the guard built chains, but no chain of Windows is in the log')
            for e in window:
                if e['time'] < row['asked'] or e['flags'] & DISABLE_AUTH_ROOT_AUTO_UPDATE:
                    continue
                if any(covers(g, e) for g in guarded):
                    covered += 1
                    continue
                failures.append(f'{stage} {row["cab"]}: Windows built {e["subject"]} usage={e["usage"]} flags={e["flags"]:X} '
                                f'at {stamp_time(e) or "the current time"} with {len(e["additional"])}+{e["overflow"]} '
                                f'additional certificates, which no guard build matches')
        runner = os.path.join(folder, f'runner-{stage}.txt')
        exit_line = [line.strip() for line in text(runner).splitlines() if line.startswith('exit ')] \
            if os.path.exists(runner) else []
        print(f'{stage}: {len(rows)} cabinets {counts}; {len(events)} chain builds, {covered} of Windows\' covered; '
              f'runner {exit_line[-1:] or ["missing"]}')
        if not rows:
            failures.append(f'{stage}: no answers')
        if exit_line[-1:] != ['exit 0']:
            failures.append(f'{stage}: the runner did not pass')
    previous = None
    for name in ['0-initial'] + stages + ['9-final']:
        path = os.path.join(folder, f'stores-{name}.txt')
        if not os.path.exists(path):
            failures.append(f'the store snapshot {name} is missing')
            continue
        current = set(text(path).splitlines())
        if previous is not None and current != previous[1]:
            added = sorted(current - previous[1])
            removed = sorted(previous[1] - current)
            failures.append(f'the machine stores changed in {name} (after {previous[0]}): added {added} removed {removed}')
        previous = (name, current)
    for stage in stages:
        before, after = (os.path.join(folder, f'user-stores-{stage}-{when}.txt') for when in ('before', 'after'))
        if not (os.path.exists(before) and os.path.exists(after)):
            failures.append(f'{stage}: the user store listings are missing')
            continue
        first, second = set(text(before).splitlines()), set(text(after).splitlines())
        if first != second:
            failures.append(f'the user stores changed in {stage}: added {sorted(second - first)} removed {sorted(first - second)}')
    if not any('store' in failure for failure in failures):
        print('machine and user stores: no stage changed them')
    for failure in failures:
        print('FAIL', failure)
    print('PASS' if not failures else f'{len(failures)} failures')
    return 0 if not failures else 1


if __name__ == '__main__':
    sys.exit(main(sys.argv[1]))
