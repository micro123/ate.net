"""Prove that the acceptance checks reject inconsistent copies. No test output is modified."""
import argparse
from contextlib import contextmanager
from copy import deepcopy
import json
from pathlib import Path
from runpy import run_path
from unittest.mock import patch
from zipfile import ZipFile


HERE = Path(__file__).resolve().parent
checks = run_path(str(HERE / "check-endurance.py"))


@contextmanager
def rejected(label):
    try:
        yield
    except ValueError as error:
        if label not in str(error):
            raise AssertionError(f"expected {label}, got {error}") from error
    else:
        raise AssertionError("accepted inconsistent copy: " + label)


def journal_cases(text):
    lines = text.splitlines(keepends=True)
    partial = "".join(lines[:-1])
    with rejected("no final report"):
        checks["review_text"](partial, False)
    # The active writer may have flushed only part of its final line.
    if checks["review_text"](partial + lines[-1][:16], True)["status"] != "in progress":
        raise AssertionError("partial journal reported success")
    header, *rows, summary = [json.loads(s) for s in lines]
    wrong = deepcopy(header["versions"])
    for item in wrong:
        if item["Version"] == 3:
            item["Digest"] = "0" * 64
    cases = [
        (header, "versions", wrong, "rollback"),
        (header, "target", -1, "target"),
        (rows[0], "pid", header["pid"] + 1, "batch 1"),
        (rows[1], "key", rows[0]["key"], "batch 2"),
        (rows[1], "elapsed", rows[0]["elapsed"], "timing"),
        (rows[2], "version", 1, "case 3"),
        (rows[4], "kind", "normal", "case 5"),
        (rows[4], "MaxCancelMs", 5001, "timing 5"),
        (rows[5], "MaxRecoveryMs", 15001, "timing 6"),
        (rows[6], "Private", 512 * 2**20 + 1, "resource peak"),
        (rows[7], "Handles", 1025, "resource peak"),
        (rows[8], "Measurements", 0, "data count"),
        (rows[8], "Samples", 0, "data count"),
        (rows[8], "Reports", 0, "report"),
        (rows[8], "ReviewOnly", 0, "report"),
        (summary, "unique", 0, "outcome totals"),
        (summary, "baselineBytes", -1, "sample summary"),
        (summary, "handleGrowth", 1024, "sample summary"),
        (summary, "replaySeconds", 0, "no replay"),
        (summary, "Maxima", {}, "missing comparison"),
        (summary, "Maxima", summary["Maxima"] | {"sample": .1}, "reference error sample"),
    ]
    if "PackageId" in header["versions"][0]:
        duplicate = deepcopy(header["versions"])
        duplicate[2]["PackageId"] = duplicate[0]["PackageId"]
        cases += [
            (header, "versions", duplicate, "package identities"),
            (summary, "auditSeconds", 0, "independent report audit"),
        ]
    for row, field, changed, reason in cases:
        original = row[field]
        row[field] = changed
        with rejected(reason):
            checks["check"](rows, header, summary)
        row[field] = original
    for field, high in (("Handles", 1024), ("Private", 512 * 2**20)):
        # All samples meet the absolute limit, but the post-warmup median has grown too far.
        changed = [r | {field: 100 if n < 64 else high} for n, r in enumerate(rows)]
        with rejected(field + " growth"):
            checks["check"](changed, header, None)
    return len(cases) + 3


def release_cases(directory):
    app = "Ate.Studio"
    with ZipFile(directory / (app + "-win-x64.zip")) as archive:
        meta = json.loads(archive.read("ate-release.json"))
        files = {name: archive.read(name) for name in meta["files"]
                 if name.startswith(("Ate.", "SimpleSharp.")) and name.endswith((".dll", ".exe"))}
    version = meta["version"]
    verify = run_path(str(HERE.parent / "deploy.py"))["verify_revision"]
    host, framework = verify(files, version)
    base = version.removesuffix("-local")
    for label in (base, base + "-local"):
        if verify(files, label) != (host, framework):
            raise AssertionError("inconsistent base revision")
    with rejected("expected a Git revision"):
        verify(files, base + "-local-local")

    def other(value):
        return ("0" if value[0] != "0" else "1") + value[1:]

    # Keep every executable and library checksum valid, change only the claimed build or data root.
    read = ZipFile.read
    cases = [("version", other(version), "differs from Release"),
             ("userDirectory", "Runner", "user data location"),
             ("simulationOnly", not meta["simulationOnly"], "release type")]
    if meta["format"] == "ATE.NET/Host/3":
        cases += [("entry", "Ate.Runner.exe", "desktop entry"),
                  ("deployment", "self-contained", "desktop entry")]
    for field, value, reason in cases:
        def changed(z, name):
            if name == "ate-release.json":
                return json.dumps(meta | {field: value}).encode()
            return read(z, name)

        with patch.object(ZipFile, "read", changed), rejected(reason):
            checks["check_application"](directory, app)
    for name, revision in (("Ate.Engine.dll", host), ("SimpleSharp.Gui.Platform.dll", framework)):
        raw = files[name].replace(revision.encode("utf-16le"), other(revision).encode("utf-16le"))
        with rejected("mixed build revisions"):
            verify(files | {name: raw}, version)
    return len(cases) + 3


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", type=Path, default=Path("build/validation/products-stress.jsonl"))
    parser.add_argument("--distribution", type=Path, default=Path("build/managed/publish"))
    args = parser.parse_args()
    original = args.path.read_text(encoding="utf-8-sig")
    checks["review_text"](original, False, args.distribution)
    journals = journal_cases(original)
    releases = release_cases(args.distribution)
    print(f"Verified original and rejected {journals} journal and {releases} release inconsistencies.")
