# SPDX-License-Identifier: GPL-3.0-only
# SPDX-FileCopyrightText: 2026 Richard Bejtlich
"""Tests of fast_tests.py with a stand-in for dotnet:  python -I tests/fast-tests/test_fast_tests.py"""
import contextlib
import importlib.util
import io
import json
import os
import re
import subprocess
import tempfile
import unittest
from unittest import mock
from xml.sax.saxutils import quoteattr

# loaded by path: python -I leaves this folder off the import path
spec = importlib.util.spec_from_file_location("fast_tests", os.path.join(os.path.dirname(os.path.abspath(__file__)), "fast_tests.py"))
ft = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ft)

SUITE = {   # case name -> outcome
    "Made.Tests.LongTests.One": "Passed",
    "Made.Tests.LongTests.Two(text: \"a.b (c)\")": "Passed",
    "Made.Tests.CleanTests.One": "Passed",
    "Made.Tests.CleanCliTests.One": "NotExecuted",
    "Made.Tests.GameTests.One": "Passed",
    "Made.Tests.OtherTests.One": "Passed",
}


class FakeDotnet:
    """Answers the runner's dotnet calls from a made-up suite."""

    def __init__(self, suite, dies=(), leaves_out=(), build_exit=0):
        self.suite, self.dies, self.leaves_out, self.build_exit = suite, dies, leaves_out, build_exit
        self.temps, self.locked, self.folders = [], {}, []
        self.lock = None

    def __call__(self, cmd, **kw):
        def done(code, text=""):
            return subprocess.CompletedProcess(cmd, code, text, "")
        self.folders.append(kw.get("cwd"))
        if cmd[1] == "build":
            return done(self.build_exit, "error CS1002" if self.build_exit else "")
        if cmd[1] == "msbuild":
            return done(0, "made.dll\n")
        if "--ListTests" in cmd:
            return done(0, "The following Tests are available:\n" + "".join(f"    {c}\n" for c in self.suite))
        test = next(a for a in cmd if a.startswith("--TestCaseFilter:"))
        classes = re.findall(r"FullyQualifiedName~([\w.]+)\.(?=\||\)|$)", test)
        mine = {c: o for c, o in self.suite.items() if any(k + "." in c.split("(")[0] for k in classes)}
        self.temps.append(kw["env"]["TEMP"])
        for c in mine:
            self.locked[c] = bool(self.lock) and os.path.exists(self.lock)
        if any(c in self.dies for c in mine):
            return done(134)
        out = next(a for a in cmd if a.startswith("--ResultsDirectory:")).partition(":")[2]
        name = next(a for a in cmd if a.startswith("--logger:")).partition("LogFileName=")[2]
        with open(os.path.join(out, name), "w", encoding="utf-8") as f:
            f.write(f'<TestRun xmlns="{ft.TRX[1:-1]}"><Results>')
            f.writelines(f'<UnitTestResult testName={quoteattr(c)} outcome="{o}" duration="00:00:02.5"/>' for c, o in mine.items() if c not in self.leaves_out)
            f.write("</Results></TestRun>")
        return done(1 if "Failed" in mine.values() else 0)


class Runs(unittest.TestCase):
    def setUp(self):
        t = tempfile.TemporaryDirectory()
        self.addCleanup(t.cleanup)
        self.dir = t.name
        self.settings = os.path.join(self.dir, "settings.json")
        with open(self.settings, "w", encoding="utf-8") as f:
            json.dump({"project": "Made.csproj", "serial_classes": ["GameTests"], "groups": 3}, f)

    def go(self, fake, *args):
        text = io.StringIO()
        text.reconfigure = lambda **_: None
        with mock.patch.object(ft.subprocess, "run", fake), contextlib.redirect_stdout(text):
            code = ft.main(["--settings", self.settings, *args])
        lines = text.getvalue().splitlines()
        self.assertEqual(1, sum(line.startswith("RESULT: ") for line in lines))
        return code, lines[-1], text.getvalue()

    def test_every_test_runs_once_and_the_run_is_ok(self):
        fake = FakeDotnet(SUITE)
        code, last, _ = self.go(fake)
        self.assertEqual(0, code)
        self.assertIn("RESULT: OK 6 of 6 tests: 5 passed, 0 failed, 1 skipped; 3 processes", last)
        self.assertEqual(len(fake.temps), len(set(fake.temps)))   # each process has its own temp folder

    def test_every_dotnet_call_starts_in_the_project_folder(self):   # global.json, which pins the SDK, is looked up from there
        fake = FakeDotnet(SUITE)
        self.assertEqual(0, self.go(fake)[0])
        self.assertEqual({self.dir}, set(fake.folders))
        self.assertEqual(3 + len(fake.temps), len(fake.folders))   # build, find the dll, list, and one for each group

    def test_a_project_folder_that_is_not_there_is_refused_by_name(self):
        with open(self.settings, "w", encoding="utf-8") as f:
            json.dump({"project": "gone/Made.csproj"}, f)
        text = io.StringIO()
        with contextlib.redirect_stderr(text), self.assertRaises(SystemExit) as stop:
            ft.main(["--settings", self.settings])
        self.assertEqual(2, stop.exception.code)
        self.assertIn("gone", text.getvalue())

    def test_a_failing_test_in_one_group_fails_the_run(self):
        code, last, text = self.go(FakeDotnet({**SUITE, "Made.Tests.OtherTests.One": "Failed"}))
        self.assertEqual(1, code)
        self.assertIn("RESULT: FAILED (1 tests failed)", last)
        self.assertIn("Made.Tests.OtherTests.One", text)

    def test_a_group_that_dies_without_results_fails_the_run(self):
        code, last, _ = self.go(FakeDotnet(SUITE, dies=["Made.Tests.LongTests.One"]))
        self.assertEqual(1, code)
        self.assertRegex(last, r"RESULT: FAILED \(group-\d gave no results \(exit 134\); \d listed tests didn't run\)")

    def test_a_listed_test_without_a_result_fails_the_run(self):
        code, last, text = self.go(FakeDotnet(SUITE, leaves_out=["Made.Tests.LongTests.One"]))
        self.assertEqual(1, code)
        self.assertIn("1 listed tests didn't run", last)
        self.assertIn("NOT RUN Made.Tests.LongTests.One", text)

    def test_a_failed_build_cannot_run(self):
        code, last, _ = self.go(FakeDotnet(SUITE, build_exit=1))
        self.assertEqual((2, "RESULT: CANNOT RUN (the build failed (dotnet build, exit 1))"), (code, last))

    def test_without_dotnet_it_cannot_run_and_says_so(self):
        for error in (FileNotFoundError, PermissionError):   # the second one is WSL's
            def missing(*_, **__):
                raise error("dotnet")
            code, last, _ = self.go(missing)
            self.assertEqual(2, code)
            self.assertIn("RESULT: CANNOT RUN (dotnet isn't on the PATH", last)

    def test_a_serial_class_that_is_not_there_cannot_run(self):
        code, last, _ = self.go(FakeDotnet(SUITE), "--serial-classes", "GameTests,GaemTests")
        self.assertEqual(2, code)
        self.assertIn("name no test class: GaemTests;", last)

    def test_old_results_do_not_count_and_other_files_in_the_out_folder_stay(self):
        out = os.path.join(self.dir, "out")
        os.makedirs(out)
        for name in ("group-1.trx", "mine.txt"):
            with open(os.path.join(out, name), "w", encoding="utf-8") as f:
                f.write("old")
        code, last, _ = self.go(FakeDotnet(SUITE, dies=list(SUITE)), "--out", out)
        self.assertEqual(1, code)
        self.assertIn("6 listed tests didn't run", last)
        self.assertFalse(os.path.exists(os.path.join(out, "group-1.trx")))
        self.assertTrue(os.path.exists(os.path.join(out, "mine.txt")))

    def test_the_lock_file_is_there_only_while_the_serial_classes_run(self):
        fake = FakeDotnet(SUITE)
        fake.lock = os.path.join(self.dir, "a.lock")
        code, _, _ = self.go(fake, "--groups", "1", "--lock", fake.lock)
        self.assertEqual(0, code)
        self.assertEqual(["Made.Tests.GameTests.One"], [c for c, locked in fake.locked.items() if locked])
        self.assertFalse(os.path.exists(fake.lock))

    def test_a_lock_file_that_exists_is_left_alone_and_the_next_one_is_used(self):
        held, free = os.path.join(self.dir, "a.lock"), os.path.join(self.dir, "b.lock")
        with open(held, "w", encoding="utf-8") as f:
            f.write("someone else")
        self.assertEqual(free, ft.take_lock([held, free]))
        with open(held, encoding="utf-8") as f:
            self.assertEqual("someone else", f.read())

    def test_saved_times_are_read_back(self):
        self.assertEqual(0, self.go(FakeDotnet(SUITE), "--save-times")[0])
        self.assertEqual(5.0, ft.read_times(os.path.join(self.dir, "times.tsv"))["Made.Tests.LongTests"])


class Deal(unittest.TestCase):
    TIMES = {f"N.C{i}": float(i) for i in range(40)}

    def test_every_class_is_dealt_exactly_once(self):
        classes = set(self.TIMES) | {"N.New1", "N.New2"}   # two that have no time
        for groups in (1, 2, 5, 8, 60):
            dealt = [c for p in ft.deal(classes, self.TIMES, groups, ["C3", "C4"]) for run in p for c in run]
            self.assertEqual(sorted(classes), sorted(dealt))

    def test_the_processes_take_about_equal_time_and_the_serial_classes_stay_together(self):
        processes = ft.deal(set(self.TIMES), self.TIMES, 4, ["C39", "C2"])
        self.assertEqual(["N.C2", "N.C39"], processes[0][0])
        load = [sum(self.TIMES[c] for run in p for c in run) for p in processes]
        self.assertLess(max(load) - min(load), 10)

    def test_class_of_a_case_with_dots_and_brackets_in_its_arguments(self):
        self.assertEqual("N.S.C", ft.class_of('N.S.C.M(path: "a.b (c).d")'))


if __name__ == "__main__":
    unittest.main()
