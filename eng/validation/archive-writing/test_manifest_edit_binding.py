"""What the release manifest must refuse for a listed edit-storage route: a label with nothing behind it.

`NativeEditStorage.Qualified` lists a route only with its own evidence (`AWQ-<rid>-<fs>/edit`), and the manifest refuses
a listed route whose evidence it does not carry. That refusal alone was satisfied by any file under the right ID: one
review wrote a manifest whose three edit routes were satisfied by a 32-byte text file, and another whose
`.../edit/check` report said in its own words that the archive was NOT edit-storage evidence. The listing of `a4606689`
shows what it permitted in practice - its three `.../edit` entries are byte-identical to its `.../full` entries, the
archive lane's own archive under a second label. Binding the report to the archive by digest was not enough either: the
next review carried one machine's lane, with its own true report, under all three routes, and the manifest took it for
all three.

So `check_edit_storage_evidence.py` names the archive it accepted by digest and the system that ran it, and the manifest
requires the report carried under a route's own `.../check` to accept the very archive carried under that route's ID, on
that route's own system, by a line whose whole tail it reads. These cases are that requirement: what it accepts, and
every way of satisfying the older, weaker refusals that it now turns down. Each report here is written by the committed
check itself, so nothing in this file can agree with the manifest while the check disagrees.

What this requirement does not establish: that an archive is a machine's own sealed run. The manifest reads bytes and
text, so a file built to this shape, with a report the check wrote for it, satisfies it - which is what the accepting
case here does on purpose. What makes an archive a run is the runner that sealed it on its own
machine, and what makes a report the committed check's own is whoever carried it; what this adds is that the report,
the archive and the route cannot be moved apart or mixed up afterwards.

The archive-write routes beside them are not what these cases are about, but since the CAB listing (WP-X4) the manifest
reads their evidence too: each runtime's requalification bundle (`.../r2`) and CAB route bundle (`.../cab`), bound to
per-case receipts, package bytes and each runtime's payload. So the cases carry those as the manifest accepts them,
written by the CAB checks' own fixture (`eng/validation/cab-archive/cab_route_fixture.py`), and change only the
edit-storage evidence; the one case that puts the old placeholder under the route IDs shows why a label no longer passes
there either.

Run by hand, as its sibling is, from the checkout's root (isolated Python keeps the working folder off the path, so
discovery is what puts this folder on it):

    python -I -X utf8 -m unittest discover -s eng/validation/archive-writing -p "test_manifest_edit_binding.py" -v

The tool describes only the commit its own build comes from, and a build that lists CAB routes only as a clean
candidate built clean, without --allow-dirty. So the cases run it as the CAB checks do: this checkout's build inputs,
committed under no ref, in a clean clone where the tool is built with its outputs outside it (`cab_route_fixture.Variant`).
That needs the .NET SDK and about a minute.
"""
from __future__ import annotations

import contextlib
import importlib.util
import io
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
import unittest.mock

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
# The three routes this build lists, and the first line each machine's own record opens with (its host name a role). The
# tool names the ID it refuses, so a changed list fails here by name rather than silently passing.
ROUTES = {
    'AWQ-win-x64-NTFS': 'Microsoft Windows 11 Pro 10.0.26220.0',
    'AWQ-linux-x64-ext4': 'Linux linux-test 7.0.0-43-generic #43 SMP x86_64 GNU/Linux',
    'AWQ-osx-arm64-apfs': 'Darwin macos-test 27.0.0 Darwin Kernel Version 27.0.0 arm64',
}


def load_route_fixture():
    specification = importlib.util.spec_from_file_location(
        'cab_route_fixture', ROOT / 'eng' / 'validation' / 'cab-archive' / 'cab_route_fixture.py')
    module = importlib.util.module_from_spec(specification)
    specification.loader.exec_module(module)
    return module


routes = load_route_fixture()
checker = routes.checker  # the committed check, as the route fixture loaded it from this folder
fixtures = routes.fixtures  # its archive fixtures, so one source makes both sides' evidence


@unittest.skipIf(shutil.which('dotnet') is None, 'the .NET SDK is not on this machine')
class ManifestEditBinding(unittest.TestCase):
    tool: Path
    packages: list = []
    payloads: list = []

    @classmethod
    def setUpClass(cls):
        # A tool that does not build fails every case rather than skipping them: fourteen skips read as a pass with
        # nothing run (the fifty-sixth review). A machine without the SDK skips, above, as it cannot run them at all.
        clone = routes.Variant('edit-binding', {})
        cls.addClassCleanup(clone.close)
        cls.tool, cls.repo, cls.commit, cls.tree = clone.tool, clone.repo, clone.commit, clone.tree
        cls.inventory = json.loads(routes.INVENTORY.read_text(encoding='utf-8'))

    # ---------------------------------------------------------------- the evidence these cases are made of

    def accepted(self, folder, system, leaf='edit-lane-evidence.zip', **differences):
        """An archive the committed check accepts, and that check's own report on it, written by the check itself."""
        folder = Path(folder)
        folder.mkdir(parents=True, exist_ok=True)
        archive = fixtures.archive(folder, leaf, fixtures.files(system=system, **differences))
        report = folder / (leaf + '.check.txt')
        with contextlib.redirect_stdout(io.StringIO()):
            with unittest.mock.patch.object(sys, 'argv', ['check', str(archive), '--out', str(report)]):
                self.assertEqual(0, checker.main(), 'the check refuses its own fixture')
        return archive, report

    def archive_routes(self, directory):
        """The archive-write routes' own evidence, which this requirement does not speak about: each runtime's
        requalification and CAB route bundles with their receipts, and the package files those name, as the manifest
        accepts them."""
        built = routes.BundleBuilder(Path(directory) / 'archive-routes', self.commit, self.tree, self.inventory,
                                     tool=self.tool)
        self.packages, self.payloads = built.packages, built.payloads
        return list(built.evidence)

    def every_route(self, directory):
        """One accepted archive and report per route, each recording that route's own system."""
        return {route: self.accepted(Path(directory) / route, system)
                for route, system in ROUTES.items()}

    def manifest(self, evidence, extra=()):
        """Run the tool over one set of (id, file) evidence and the archive routes' packages and payloads: its exit
        code, what it said, and what it wrote."""
        with tempfile.TemporaryDirectory() as directory:
            return routes.run_manifest(self.tool, self.repo, Path(directory) / 'manifest.json', evidence, self.packages,
                                       extra, payloads=self.payloads)

    def assertRefusedLine(self, line, said):
        """The refusal as the tool's whole line, so an ID it names is not taken for a longer one."""
        self.assertIn('Release manifest refused: ' + line, said.splitlines(), said)

    # ---------------------------------------------------------------- what it accepts

    def test_accepts_every_route_whose_check_accepts_the_archive_it_carries(self):
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(0, code, said)
            self.assertIn('33 archive routes and 3 edit-storage routes listed', said)
            # Per runtime: its requalification and CAB route bundles, and its edit archive and the check of it.
            self.assertEqual(12, len(written['evidence']))

    # ---------------------------------------------------------------- and what it does not

    def test_refuses_a_remote_package_naming_evidence_the_manifest_does_not_carry(self):
        """Nine of this candidate's fourteen packages were built on their own machines and are recorded by the digest
        their own log states, so the entry naming that log is what ties each to a sealed run. Nothing held that rule."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            remote = ('win-x64:portable=FileCat-1.0.0-dev-win-x64-portable.zip:' + '0' * 64 +
                      ':1024:AWQ-win-x64-NTFS/no-such-log')
            code, said, written = self.manifest(evidence, extra=['--remote-package', remote])
            self.assertEqual(2, code, said)
            self.assertIn('A remote package names evidence this manifest does not carry: AWQ-win-x64-NTFS/no-such-log',
                          said)
            self.assertIsNone(written)

    def test_refuses_evidence_whose_id_only_begins_like_a_route_s(self):
        """An entry counts for a route when it is the route's ID or lies below it, which is a separator apart:
        `AWQ-win-x64-NTFS/r2-notes` is neither, and taking it for the route's requalification would satisfy all ten
        of that route's formats with a note."""
        with tempfile.TemporaryDirectory() as directory:
            note = Path(directory) / 'notes.txt'
            note.write_text('a note about the win-x64 route', encoding='utf-8')
            evidence = [(name + '-notes', note) if name.endswith('/r2') else (name, path)
                        for name, path in self.archive_routes(directory)]
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertRefusedLine('A listed route names evidence this manifest does not carry: AWQ-win-x64-NTFS/r2', said)
            self.assertIsNone(written)

    def test_refuses_a_listed_route_that_carries_no_evidence_at_all(self):
        """The refusal every route rests on, edit-storage or not, and the one ledger rows 4, 8 and 13 cite: nothing
        in either suite held it, so removing it would have written a manifest for routes with no evidence at all."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = []
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)  # the archive-write routes carry nothing
            self.assertEqual(2, code, said)
            self.assertRefusedLine('A listed route names evidence this manifest does not carry: AWQ-win-x64-NTFS/r2', said)
            self.assertIsNone(written)

    def test_refuses_a_label_under_the_archive_routes_own_ids(self):
        """What these cases carried for the archive-write routes before CAB was listed: one text file under each route's
        ID. A listed route's ID now names a bundle the manifest reads, so a label under it is refused by name."""
        with tempfile.TemporaryDirectory() as directory:
            label = Path(directory) / 'full-run-evidence.zip'
            label.write_text('the archive lanes have their own evidence and their own checks', encoding='utf-8')
            evidence = [(name, label) for name, _ in self.archive_routes(directory)]
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('AWQ-win-x64-NTFS/r2', said)
            self.assertIn('Invalid evidence JSON', said)
            self.assertIsNone(written)

    def test_refuses_a_route_that_carries_an_archive_and_no_check_of_it(self):
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, (archive, _) in self.every_route(directory).items():
                evidence.append((route + '/edit', archive))
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('needs the check of its archive under AWQ-win-x64-NTFS/edit/check, not 0 of them', said)
            self.assertIsNone(written)

    def test_refuses_a_file_that_is_not_the_archive_its_check_accepted(self):
        """The 32-byte text file a review got a manifest out of, now with a real report beside it."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            lanes = self.every_route(directory)
            label = Path(directory) / 'holiday-photo-notes.txt'
            label.write_text('nothing was run to make this file', encoding='utf-8')
            for route, (_, report) in lanes.items():
                evidence += [(route + '/edit', label), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('does not accept the archive carried under AWQ-win-x64-NTFS/edit', said)
            self.assertIn('holiday-photo-notes.txt', said)
            self.assertIsNone(written)

    def test_refuses_a_check_of_another_archive_of_the_same_name_and_system(self):
        """Only the digest can refuse this one. Each route here carries one `edit-lane-evidence.zip` and the real
        report of a second archive of that same name, from that same route's own system, differing only in bytes -
        which is how two rounds' real archives differ, by content and never by name. Swapping reports between routes
        would not test the digest: their systems differ, and the system would refuse it first."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, system in ROUTES.items():
                archive, _ = self.accepted(Path(directory) / route / 'ran', system)
                twin, report = self.accepted(Path(directory) / route / 'also-ran', system, log='[xUnit.net] again\n')
                self.assertNotEqual(archive.read_bytes(), twin.read_bytes())
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('does not accept the archive carried under', said)
            self.assertIn('sha256', said)
            self.assertIsNone(written)

    def test_refuses_one_system_s_lane_carried_under_another_route(self):
        """An archive bound only by its digest is bound to no route: the Windows lane, with its own true report,
        satisfied all three listed routes until the report named the system it had read."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            archive, report = self.accepted(Path(directory) / 'one-machine', ROUTES['AWQ-win-x64-NTFS'])
            for route in ROUTES:
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('AWQ-linux-x64-ext4/edit/check', said)
            self.assertIn(', linux, sha256 ', said)  # what that route's own report would have had to say
            self.assertIsNone(written)

    def test_refuses_a_verdict_quoted_inside_a_longer_line(self):
        """The line has to begin and end as the check writes it, and each anchor is asked for on its own: a note that
        quotes a true verdict after something else keeps the tail, and one that adds a word after it keeps the head.
        Either way the line is somebody's sentence about the check's words, not the check's own line."""
        for what, lead, trail in (('its start', 'NOTE (ignore): ', ''), ('its end', '', ' - superseded')):
            with self.subTest(what):
                with tempfile.TemporaryDirectory() as directory:
                    evidence = self.archive_routes(directory)
                    for route, (archive, report) in self.every_route(directory).items():
                        verdict = report.read_text(encoding='utf-8').splitlines()[0]
                        report.write_text(lead + verdict + trail + '\n', encoding='utf-8', newline='\n')
                        evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
                    code, said, written = self.manifest(evidence)
                    self.assertEqual(2, code, said)
                    self.assertIn('does not accept the archive carried under', said)
                    self.assertIsNone(written)

    def test_refuses_a_check_that_says_the_archive_is_not_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            # A run whose machine record does not name the gate: the check refuses it, in its own words.
            contents = fixtures.files(gate=False)
            archive = fixtures.archive(directory, 'edit-skipped-evidence.zip', contents)
            self.assertNotEqual([], checker.check(archive)[0])
            report = Path(directory) / 'refusal.txt'
            with contextlib.redirect_stdout(io.StringIO()):
                with unittest.mock.patch.object(sys, 'argv', ['check', str(archive), '--out', str(report)]):
                    self.assertEqual(1, checker.main())
            self.assertIn('NOT edit-storage evidence', report.read_text(encoding='utf-8'))
            for route in ROUTES:
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('does not accept the archive carried under', said)
            self.assertIsNone(written)

    def test_refuses_a_line_that_claims_the_gate_was_off_between_its_two_ends(self):
        """The whole tail is read, not the two ends: a hand-written line with the right head and the right digest, and
        the gate at 0 in between, is a line the check would never write."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, system in ROUTES.items():
                archive, report = self.accepted(Path(directory) / route, system)
                verdict = report.read_text(encoding='utf-8').splitlines()[0]
                report.write_text(verdict.replace(checker.GATE + ' in force', checker.GATE_NAME + '=0 in force')
                                  .replace('passed,', 'passed, nothing ran,') + '\n', encoding='utf-8', newline='\n')
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('does not accept the archive carried under', said)
            self.assertIsNone(written)

    def test_refuses_an_archive_renamed_after_its_check_read_it(self):
        """The head of the verdict line is the archive's own name, so a file renamed after its check read it is
        refused until the check is run again - a re-reading that costs nothing. Without this case nothing measured the
        head: equal bytes give an equal digest, so the digest alone would have accepted the renamed file."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, system in ROUTES.items():
                archive, report = self.accepted(Path(directory) / route, system)
                renamed = archive.with_name('edit-renamed-evidence.zip')
                archive.rename(renamed)
                evidence += [(route + '/edit', renamed), (route + '/edit/check', report)]
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('does not accept the archive carried under', said)
            self.assertIn('edit-renamed-evidence.zip: edit-storage evidence,', said)
            self.assertIsNone(written)

    def test_refuses_two_checks_under_one_route_s_id(self):
        """The twin of the case below, and measured by nothing until now: with two reports under one route's
        `.../edit/check` the tool read the first by the order of its arguments, and the other sat in the manifest as
        that route's evidence too."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            lanes = self.every_route(directory)
            for route, (archive, report) in lanes.items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            spare, other = self.accepted(Path(directory) / 'spare', ROUTES['AWQ-win-x64-NTFS'])
            evidence.append(('AWQ-win-x64-NTFS/edit/check', other))
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('needs the check of its archive under AWQ-win-x64-NTFS/edit/check, not 2 of them', said)
            self.assertIsNone(written)

    def test_refuses_two_archives_under_one_route_s_id(self):
        """Which of them the check accepted would decide the listing, so the manifest will not choose."""
        with tempfile.TemporaryDirectory() as directory:
            evidence = self.archive_routes(directory)
            for route, (archive, report) in self.every_route(directory).items():
                evidence += [(route + '/edit', archive), (route + '/edit/check', report)]
            spare, _ = self.accepted(Path(directory) / 'spare', ROUTES['AWQ-win-x64-NTFS'])
            evidence.append(('AWQ-win-x64-NTFS/edit', spare))
            code, said, written = self.manifest(evidence)
            self.assertEqual(2, code, said)
            self.assertIn('needs one archive of its own under AWQ-win-x64-NTFS/edit, not 2', said)
            self.assertIsNone(written)


if __name__ == '__main__':
    unittest.main()
