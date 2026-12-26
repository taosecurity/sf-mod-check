# SPDX-License-Identifier: GPL-3.0-only
# SPDX-FileCopyrightText: 2026 Richard Bejtlich
r"""Runs an xunit test project in several test processes at once and proves that every test ran.

It builds once, asks the build for its list of test cases, deals the test classes into groups of about equal time
(times.tsv), and runs each group in its own process with its own temp folder. The run is OK only when every group gave
results, no test failed, and the cases that ran are exactly the cases the build lists.

Example, six processes at once on the settings beside this script:

  python -I tests/fast-tests/fast_tests.py --groups 6

Nothing about one repo is in this script. settings.json beside it holds:

  project         the test project, from the settings file's folder
  configuration   Debug or Release
  build_args      extra arguments for dotnet build, such as -p:Name=value
  serial_classes  test classes that run one after another in a process of their own (they share something outside)
  groups          how many test processes run at once

Exit codes: 0 OK, 1 a test failed or didn't run, 2 the run couldn't start (bad arguments, build or list failed).
"""
import argparse
import collections
import concurrent.futures
import json
import os
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
TRX = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


class CannotRun(Exception):
    pass


def class_of(case):
    """Name.Space.Class.Method(args) -> Name.Space.Class"""
    return case.split("(")[0].rpartition(".")[0]


def deal(classes, times, groups, serial_classes=()):
    """Deals the classes over the processes, the longest first, each to the process with the least time so far.

    Returns a list of processes; each is a list of test runs (lists of classes) that it does one after another. The
    first process starts with the serial classes, when there are any. A class without a time counts as a middling one.
    """
    middling = statistics.median(times.values()) if times else 1.0
    seconds = {c: times.get(c, middling) for c in classes}
    short = {c: c.rpartition(".")[2] for c in classes}
    serial = sorted(c for c in classes if short[c] in serial_classes)
    load = [0.0] * groups
    load[0] = sum(seconds[c] for c in serial)
    dealt = [[] for _ in range(groups)]
    for c in sorted(set(classes) - set(serial), key=lambda c: (-seconds[c], c)):
        g = load.index(min(load))
        load[g] += seconds[c]
        dealt[g].append(c)
    processes = [[run] if run else [] for run in dealt]
    if serial:
        processes[0].insert(0, serial)
    return [p for p in processes if p]


def read_results(trx):
    """[(case name, outcome, seconds, message)] of one results file; None when it is missing or cut short."""
    try:
        root = ET.parse(trx).getroot()
    except (OSError, ET.ParseError):
        return None
    rows = []
    for r in root.iter(TRX + "UnitTestResult"):
        h, m, s = (r.get("duration") or "0:0:0").split(":")
        rows.append((r.get("testName"), r.get("outcome"), int(h) * 3600 + int(m) * 60 + float(s), r.findtext(f".//{TRX}Message") or ""))
    return rows


def judge(listed, runs):
    """The result line's numbers and problems, from the listed case names and each run's (name, exit code, rows or None)."""
    ran, outcomes, problems = collections.Counter(), collections.Counter(), []
    for name, code, rows in runs:
        if not rows:
            problems.append(f"{name} gave no results (exit {code})")
            continue
        ran.update(r[0] for r in rows)
        outcomes.update(r[1] for r in rows)
        if code != 0 and all(r[1] != "Failed" for r in rows):
            problems.append(f"{name} ended with exit {code} and no failed test")
    missing, extra = collections.Counter(listed) - ran, ran - collections.Counter(listed)
    if missing:
        problems.append(f"{sum(missing.values())} listed tests didn't run")
    if extra:
        problems.append(f"{sum(extra.values())} results are not in the list or ran twice")
    other = sum(ran.values()) - outcomes["Passed"] - outcomes["Failed"] - outcomes["NotExecuted"]
    if other:
        problems.append(f"{other} tests ended neither passed, failed nor skipped")
    if outcomes["Failed"]:
        problems.insert(0, f"{outcomes['Failed']} tests failed")
    counts = f"{sum(ran.values())} of {len(listed)} tests: {outcomes['Passed']} passed, {outcomes['Failed']} failed, {outcomes['NotExecuted']} skipped"
    return counts, problems, missing, extra


def dotnet(args, what, folder):
    try:
        p = subprocess.run(["dotnet", *args], cwd=folder, stdin=subprocess.DEVNULL, capture_output=True, text=True, encoding="utf-8", errors="replace")
    except (FileNotFoundError, PermissionError):   # WSL finds Windows' dotnet folder and may not run it
        raise CannotRun("dotnet isn't on the PATH; add the .NET SDK's folder to it (often ~/.dotnet on Linux)") from None
    if p.returncode != 0:
        raise CannotRun(f"{what} failed (dotnet {args[0]}, exit {p.returncode}):\n" + (p.stdout + p.stderr)[-3000:])
    return p.stdout


def listed_cases(text):
    """The case names in the output of dotnet vstest --ListTests."""
    return [line[4:] for line in text.splitlines() if line.startswith("    ")]


def run_group(dll, name, classes, only, out, temp, folder):
    test = "|".join(f"FullyQualifiedName~{c}." for c in classes)
    if only:
        test = f"({test})&({only})"
    os.makedirs(temp)
    env = {**os.environ, "TEMP": temp, "TMP": temp, "TMPDIR": temp}
    start = time.time()
    with open(os.path.join(out, name + ".log"), "w", encoding="utf-8") as log:
        code = subprocess.run(["dotnet", "vstest", dll, "--TestCaseFilter:" + test, f"--logger:trx;LogFileName={name}.trx", "--ResultsDirectory:" + out],
                              stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT, env=env, cwd=folder).returncode
    rows = read_results(os.path.join(out, name + ".trx"))
    print(f"{name}: {len(classes)} classes, {len(rows or [])} tests, exit {code}, {time.time() - start:.0f} s", flush=True)
    return name, code, rows


def take_lock(files):
    """Creates the first of the files that doesn't exist yet and returns it; waits while all of them exist."""
    waiting = False
    while True:
        for f in files:
            try:
                with open(f, "x", encoding="utf-8") as h:
                    h.write(f"fast_tests.py, process {os.getpid()}, {time.strftime('%Y-%m-%d %H:%M:%S')}\n")
                return f
            except FileExistsError:
                pass
        if not waiting:
            print("the serial classes wait for a lock file: " + ", ".join(files), flush=True)
            waiting = True
        time.sleep(10)


def read_times(path):
    if not os.path.exists(path):
        return {}
    with open(path, encoding="utf-8") as f:
        rows = [line.split("\t") for line in f.read().splitlines() if line and not line.startswith("#")]
    return {name: float(seconds) for seconds, name in rows}


def write_times(path, runs):
    seconds = collections.Counter()
    for _, _, rows in runs:
        for name, _, s, _ in rows or []:
            seconds[class_of(name)] += s
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("# seconds and test class, written by fast_tests.py --save-times; it only balances the groups\n")
        f.writelines(f"{s:.1f}\t{c}\n" for c, s in sorted(seconds.items()))


def arguments(argv):
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--settings", default=os.path.join(HERE, "settings.json"), help="the repo's settings file (default: settings.json beside this script)")
    p.add_argument("--times", help="the timing file (default: times.tsv beside the settings file)")
    p.add_argument("--groups", type=int, help="test processes at once (default: the settings file's)")
    p.add_argument("--configuration", help="Debug or Release (default: the settings file's)")
    p.add_argument("--filter", help="run only the tests this dotnet test filter picks, such as FullyQualifiedName~CleanCli")
    p.add_argument("--serial-classes", help="comma-separated class names to run in a process of their own (default: the settings file's)")
    p.add_argument("--lock", action="append", default=[], metavar="FILE",
                   help="create this file while the serial classes run, and wait for it first when it exists; give it more than once to use whichever is free")
    p.add_argument("--build-arg", action="append", default=[], metavar="ARG", help="one more argument for dotnet build, as --build-arg=--no-restore")
    p.add_argument("--no-build", action="store_true", help="test the build that is there")
    p.add_argument("--out", help="folder for each group's log and results (default: obj/fast-tests in the test project)")
    p.add_argument("--save-times", action="store_true", help="write this run's class times to the timing file (only after an OK run)")
    a = p.parse_args(argv)
    try:
        with open(a.settings, encoding="utf-8") as f:
            s = json.load(f)
        a.project = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(a.settings)), s["project"]))
    except (OSError, ValueError, KeyError) as e:
        p.error(f"the settings file {a.settings} can't be used ({type(e).__name__}: {e})")
    if not os.path.isdir(os.path.dirname(a.project)):
        p.error(f"the folder of the project {a.project} doesn't exist; correct \"project\" in {a.settings}")
    a.times = a.times or os.path.join(os.path.dirname(os.path.abspath(a.settings)), "times.tsv")
    a.groups = a.groups if a.groups is not None else s.get("groups", 4)
    a.configuration = a.configuration or s.get("configuration", "Release")
    a.build_args = s.get("build_args", []) + a.build_arg
    a.serial = a.serial_classes.split(",") if a.serial_classes is not None else s.get("serial_classes", [])
    a.out = os.path.abspath(a.out or os.path.join(os.path.dirname(a.project), "obj", "fast-tests"))
    if a.groups < 1:
        p.error("--groups must be 1 or more")
    if a.save_times and a.filter:
        p.error("--save-times needs the whole suite; leave out --filter")
    return a


def run(a):
    folder = os.path.dirname(a.project)   # dotnet starts here, so the repo's global.json picks the SDK from wherever the script is run
    if not a.no_build:
        start = time.time()
        dotnet(["build", a.project, "-c", a.configuration, *a.build_args], "the build", folder)
        print(f"built in {time.time() - start:.0f} s", flush=True)
    dll = dotnet(["msbuild", a.project, "-getProperty:TargetPath", "-p:Configuration=" + a.configuration,
                  *[x for x in a.build_args if x.startswith("-p:")]], "finding the test dll", folder).strip()
    listed = listed_cases(dotnet(["vstest", dll, "--ListTests", *(["--TestCaseFilter:" + a.filter] if a.filter else [])], "listing the tests", folder))
    if not listed:
        raise CannotRun(f"{dll} lists no tests" + (f" for the filter {a.filter}" if a.filter else ""))

    classes, times = {class_of(c) for c in listed}, read_times(a.times)
    unknown = set(a.serial) - {c.rpartition(".")[2] for c in classes}
    if unknown and not a.filter:
        raise CannotRun(f"the serial classes name no test class: {', '.join(sorted(unknown))}; correct them in {a.settings} or --serial-classes")
    os.makedirs(a.out, exist_ok=True)
    for f in os.listdir(a.out):   # an old results file must not count for this run
        if re.fullmatch(r"(group-\d+|serial)\.(trx|log)", f):
            os.remove(os.path.join(a.out, f))
    if new := sorted(classes - set(times)):
        print(f"{len(new)} classes have no time in {a.times} yet, so the groups may be uneven (--save-times adds them): " + ", ".join(new[:5]), flush=True)
    processes = deal(classes, times, a.groups, a.serial)
    temp = tempfile.mkdtemp(prefix="fast-tests-")

    def work(n, test_runs):
        done = []
        for classes in test_runs:
            serial = classes[0].rpartition(".")[2] in a.serial
            name = "serial" if serial else f"group-{n}"
            lock = take_lock(a.lock) if serial and a.lock else None
            try:
                done.append(run_group(dll, name, classes, a.filter, a.out, os.path.join(temp, name), folder))
            finally:
                if lock:
                    os.remove(lock)
        return done

    print(f"{len(listed)} tests in {len(processes)} processes at once", flush=True)
    with concurrent.futures.ThreadPoolExecutor(len(processes)) as pool:
        runs = [r for done in pool.map(work, range(1, len(processes) + 1), processes) for r in done]
    shutil.rmtree(temp, ignore_errors=True)

    for name, _, rows in runs:
        for case, outcome, _, message in rows or []:
            if outcome == "Failed":
                print(f"FAILED ({name}) {ascii(case)[1:-1]}\n    {ascii(message)[1:-1][:600]}")
    counts, problems, missing, extra = judge(listed, runs)
    for what, names in (("NOT RUN", missing), ("NOT IN THE LIST OR TWICE", extra)):
        for case in sorted(names)[:20]:
            print(f"{what} {ascii(case)[1:-1]}")
    if a.save_times and not problems:
        write_times(a.times, runs)
    return f"{counts}; {len(processes)} processes", problems


def main(argv=None):
    sys.stdout.reconfigure(encoding="utf-8")
    a = arguments(argv)
    start = time.time()
    try:
        summary, problems = run(a)
    except CannotRun as e:
        print(f"{e}\nRESULT: CANNOT RUN ({str(e).splitlines()[0].rstrip(':')})")
        return 2
    summary += f", {time.time() - start:.0f} s; logs in {a.out}"
    print(f"RESULT: FAILED ({'; '.join(problems)}) {summary}" if problems else f"RESULT: OK {summary}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
