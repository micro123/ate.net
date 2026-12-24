"""Independently check the M28 per-batch journal and optionally the matching release ZIPs."""
import argparse
from collections import Counter
from datetime import datetime
from hashlib import sha256
import json
import math
from pathlib import Path
import re
from runpy import run_path
from statistics import median
from uuid import UUID
from zipfile import ZipFile


# Counts per completed unit, then per fault interrupted at the prescribed step.
# Cancellation arrives before the first measurement. No previous sample may survive.
PRODUCTS = {
    "Converter": (36, 256 + 3 * 128, 4, 256),
    "Temperature": (25, 4 * 128, 14, 0),
    "DigitalIO": (35, 10 * 96, 7, 0),
    "Amplifier": (19, 6 * 256, 6, 3 * 256),
}
CASES = ((1, "mixed"), (1, "normal"), (2, "limits"), (3, "normal"),
         (2, "cancel"), (2, "normal"), (3, "mixed"), (3, "normal"))
OUTCOMES = {"mixed": (2, 1, 1, 0), "limits": (2, 2, 0, 0), "normal": (4, 0, 0, 0), "cancel": (0, 0, 0, 4)}
STATES = ("合格", "超限", "异常", "已取消")
MIB = 2 ** 20
HASHES = {"runner": "Ate.Runner.dll", "engine": "Ate.Engine.dll", "jit": "Jint.dll",
          "gui": "SimpleSharp.Gui.dll", "native": "simple_sharp_native.dll",
          "framework": "SimpleSharp.TestEngine.dll", "archive": "ate-release.json"}
TOLERANCES = {
    "raw": 1e-6, "sample": 1e-6, "V": 1e-6, "mV": 1e-6, "A": 1e-6,
    "count": 0, "Hz": .01, "Vrms": 1e-5, "Vpeak": 1e-5, "deg": .01, "°C": .001,
    "%": .001, "dB": .01, "fft-thd": .001, "fft-snr": .01,
    "ms": 2, "us": .5, "rise-ms": .05, "response-ms": 2, "edge-us": .5, "contact-ms": .25,
}


def require(ok, label):
    if not ok:
        raise ValueError(label)


def utc(value):
    # Reader also supports Python 3.10 and the seven fractional digits of DateTimeOffset.
    stamp, offset = value.split("+")
    require(offset == "00:00", "expected UTC sample")
    seconds, _, fraction = stamp.partition(".")
    return datetime.fromisoformat(seconds + "." + (fraction + "000000")[:6] + "+00:00")


def digest(data):
    return sha256(data).hexdigest().upper()


def assembly(package):
    names = {"RBush.Signed": "RBush", "Microsoft.CodeAnalysis.Common": "Microsoft.CodeAnalysis"}
    return names.get(package, package) + ".dll"


def check_application(directory, app, installed=None):
    name = app + "-win-x64.zip"
    path = directory / name
    binaries = {}
    with ZipFile(path) as z:
        meta = json.loads(z.read("ate-release.json"))
        files = meta["files"]
        host = meta["format"] == "ATE.NET/Host/3"
        manual = host and "Ate.Desktop.Instruments.dll" in files
        require((host or meta["format"] in ("ATE.NET/Windows/1", "ATE.NET/Windows/2")) and meta["app"] == app and
                meta["simulationOnly"] is (not manual) and meta["rid"] == "win-x64", name + " release type")
        require(meta.get("manualInstrumentTests") == (["signal.dual-generator", "measurement.waveform-recorder"]
                if manual else None), name + " instrument capabilities")
        require(meta.get("readOnlyInstruments") == (["zus.scope"] if "Ate.Instruments.Zus.dll" in files else None),
                name + " scope capabilities")
        if host:
            require(meta.get("entry") == app + ".exe" and meta.get("deployment") == "framework-dependent",
                    name + " desktop entry")
        user_dir = "<local-app-data>/Ate.Net/" + ("Runner/" if app == "Ate.Runner" else "") + "Simulation"
        require(meta.get("userDirectory") == user_dir, name + " user data location")
        require(sorted(z.namelist()) == sorted([*files, "ate-release.json"]), name + " inventory")
        require(sum(x["bytes"] for x in files.values()) == meta["bytes"], name + " total bytes")
        require(all("/" not in f and "\\" not in f and f.endswith((".dll", ".exe", ".json", ".txt"))
                    for f in files), name + " runtime content")
        require({f for f in files if not f.endswith(".dll")} == {
            app + ".exe", app + ".deps.json", app + ".runtimeconfig.json", "SimpleSharp.Gui.Pinyin-LICENSE.txt"
        }, name + " unexpected non-library")
        runtime = json.loads(z.read(app + ".runtimeconfig.json"))["runtimeOptions"]
        require(runtime["tfm"] == "net10.0" and runtime["framework"] == meta["runtime"] and
                meta["runtime"]["name"] == "Microsoft.NETCore.App" and
                meta["runtime"]["version"].startswith("10."), name + " runtime")
        deps = sorted(json.loads(z.read(app + ".deps.json"))["libraries"])
        libraries = {d.split("/")[0] for d in deps}
        runtime = {app, "Ate.Engine", "Acornima", "Jint", "SimpleSharp.Core", "SimpleSharp.Gui",
                   "SimpleSharp.Gui.Platform", "SimpleSharp.TestEngine"}
        studio = {"SimpleSharp.Gui.Charts", "SimpleSharp.Gui.Charts.Common", "SimpleSharp.Communication",
                  "SimpleSharp.TestEngine.Analysis", "SimpleSharp.TestEngine.Communication", "SimpleSharp.Values"}
        signals = {"SimpleSharp.Data", "SimpleSharp.Data.Analysis", "SimpleSharp.Data.Pipeline"}
        if host or meta["format"] == "ATE.NET/Windows/2":
            runtime |= signals | {"Ate.Controls", "SimpleSharp.Gui.RuntimeDsl"}
            studio |= {"SimpleSharp.Communication.Serial", "System.IO.Ports", "ClosedXML", "ClosedXML.Parser",
                       "DocumentFormat.OpenXml", "DocumentFormat.OpenXml.Framework", "RBush.Signed",
                       "ExcelNumberFormat", "SixLabors.Fonts", "System.IO.Packaging"}
        else:
            studio |= signals
            if "Ate.Controls" in libraries:
                runtime.add("Ate.Controls")
        if host:
            # Check both current manual-test hosts and older simulation-only hosts independently of pack.
            runtime |= {"Ate.Remote", "Ate.DeviceRuntime", "Ate.Instruments", "Ate.Power", "SimpleSharp.Values",
                        "SimpleSharp.Communication", "SimpleSharp.TestEngine.Communication"}
            if "Ate.DeviceSdk" in libraries:
                runtime.add("Ate.DeviceSdk")
            if app == "Ate.Runner":
                runtime.add("Ate.Runner.Core")
            if manual:
                runtime |= {"Ate.Desktop.Instruments", "Ate.Instruments.Fy3900", "Ate.Instruments.Zus",
                            "SimpleSharp.Communication.Serial", "System.IO.Ports"}
            elif app == "Ate.Studio" and "Ate.Instruments.Zus" in libraries:
                studio.add("Ate.Instruments.Zus")
            if "SimpleSharp.TestEngine.Results" in libraries:
                runtime |= {"SimpleSharp.Communication.Simulation", "SimpleSharp.TestEngine.Results",
                            "SimpleSharp.Gui.Measurement"}
                studio |= {"SimpleSharp.Scripting.CSharp", "SimpleSharp.Gui.CodeEditor",
                           "SimpleSharp.TestEngine.CodeGen", "SimpleSharp.TestEngine.Simulation",
                           "Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp"}
            if "Microsoft.CodeAnalysis.CSharp" in libraries:
                studio |= {"Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp"}
                require({"Microsoft.CodeAnalysis.Common/5.6.0", "Microsoft.CodeAnalysis.CSharp/5.6.0"} <= set(deps),
                        name + " compiler versions")
        expected = runtime | studio if app == "Ate.Studio" else runtime
        require(deps == meta["dependencies"] and len(libraries) == len(deps) and libraries == expected and
                all(assembly(d) in files for d in libraries), name + " dependencies")
        native = set(("brotlicommon brotlidec bz2 freetype harfbuzz icudt78 icuuc78 libpng16 "
                      "libsharpyuv libwebp libwebpdemux simple_sharp_media simple_sharp_native z").split())
        if host and "zlib1.dll" in files:
            native = (native - {"icudt78", "icuuc78", "z"}) | {"zlib1"}
        require({f for f in files if f.endswith(".dll")} == {assembly(d) for d in libraries | native},
                name + " DLL inventory")
        if installed is not None:
            # The session header fingerprints the exact Runner metadata and assemblies used by the test.
            for field, filename in HASHES.items():
                require(digest(z.read(filename)) == installed[field], filename + " differs from the installed Runner")
            require(meta["bytes"] < 50*MIB and path.stat().st_size < 25*MIB, name + " size")
        for filename, entry in files.items():
            data = z.read(filename)
            require(len(data) == entry["bytes"] and digest(data) == entry["sha256"].upper(), name + " " + filename)
            if filename.startswith(("Ate.", "SimpleSharp.")) and filename.endswith((".exe", ".dll")):
                binaries[filename] = data
    # Labels such as "candidate" are also used to test deployment. Only a Git label claims a revision.
    versions = None
    if re.fullmatch("[0-9a-fA-F]{7,40}(-local)?", meta["version"]):
        verify_revision = run_path(str(Path(__file__).resolve().parents[1] / "deploy.py"))["verify_revision"]
        versions = verify_revision(binaries, meta["version"])
    return meta, versions


def check_distribution(directory, header, versions):
    runner, runtime_build = check_application(directory, "Ate.Runner", header)
    studio, editor_build = check_application(directory, "Ate.Studio")
    require(runtime_build == editor_build, "different application or framework builds")
    require(studio["format"] == runner["format"] and studio["version"] == runner["version"] and
            studio["runtime"] == runner["runtime"] and
            studio["userDirectory"] != runner["userDirectory"], "application versions or data roots")
    shared = {k for k in runner["files"] if not k.startswith("Ate.Runner.")}
    require(all(studio["files"].get(k) == runner["files"][k] for k in shared), "shared file mismatch")
    runner_only = set(runner["dependencies"]) - set(studio["dependencies"])
    require(runner_only == {d for d in runner["dependencies"] if d.startswith(("Ate.Runner/", "Ate.Runner.Core/"))},
            "shared dependency versions")
    added = {assembly(d.split("/")[0]) for d in set(studio["dependencies"]) - set(runner["dependencies"])}
    require(set(studio["files"]) == shared | added |
            {"Ate.Studio.exe", "Ate.Studio.deps.json", "Ate.Studio.runtimeconfig.json"}, "Studio inventory")

    packages = {(v["Name"], v["Version"]): v["PackageId"] for v in header["versions"] if "PackageId" in v}
    if runner["format"] == "ATE.NET/Host/3":
        require(packages.keys() == versions.keys(), "missing package identities")
    with ZipFile(directory / "Ate.VirtualProducts.zip") as z:
        guide = z.read("README.md").decode("utf-8-sig")
        inventory = {"README.md"}
        for product in PRODUCTS:
            name = product + "-v1.atepkg"
            require(name in guide, "missing example in guide " + name)
            inventory.add("packages/" + name)
            data = z.read("packages/" + name)
            require(data == (directory / "VirtualProducts" / name).read_bytes(), "loose package " + name)
            if packages:
                require(digest(data) == packages[product, 1], "installed package " + name)
            model = json.loads(data)
            release = model["Release"]
            require(model["Format"] == "ATE.NET/Simulation/1" and
                    release["Name"] == product and release["Version"] == 1, name)
            # Compare the frozen bytes, preserving the exporter's escaped Unicode and property order.
            envelope, _ = data.rsplit(b',"Checksum":', 1)
            _, source = envelope.split(b'"Source":', 1)
            source, _ = source.rsplit(b',"Digest":', 1)
            require(digest(envelope + b"}") == model["Checksum"] and
                    digest(source) == release["Digest"] == versions[product, 1], "frozen source " + name)
            project = "projects/" + product + "/"
            files = {"driver.js": "Driver", "items.js": "Items", "flow.js": "Flow", "lab.json": "Lab"}
            inventory.update(project + f for f in (*files, "ate.files.json", "fixture.json"))
            for filename, field in files.items():
                require(z.read(project + filename).decode() == release["Source"][field], project + filename)
            require(json.loads(z.read(project + "ate.files.json")) == ["fixture.json"] and
                    release["Source"]["Extras"]["Files"] ==
                    [{"Path": "fixture.json", "Text": z.read(project + "fixture.json").decode()}], project + "fixture.json")
        require(sorted(z.namelist()) == sorted(inventory), "unexpected or repeated entry in examples")
    return runner["version"]


def check_header(header):
    mode, number = header["mode"], header["number"]
    require(mode in ("stress", "soak") and type(number) is int and header["pid"] > 0, "invalid header")
    require(re.fullmatch(r"10[.]0[.][0-9]+", header["runtimeVersion"]) and header["coreclr"],
            "expected a .NET 10 session")
    if mode == "soak":
        require(8 <= number <= 24 and header["target"] == number * 250, "invalid duration or target")
    else:
        require(number >= 96 and number % 32 == 0 and header["target"] == number, "invalid stress target")
    versions = {(x["Name"], x["Version"]): x["Digest"] for x in header["versions"]}
    require(len(versions) == len(header["versions"]) == len(PRODUCTS) * 3, "version list")
    packages = [entry["PackageId"] for entry in header["versions"] if "PackageId" in entry]
    if packages:
        # The rollback returns to identical source bytes, but the versioned envelopes differ.
        require(len(set(packages)) == len(versions) and all(re.fullmatch("[0-9A-F]{64}", p) for p in packages),
                "package identities")
    for hash_value in [*versions.values(), *(header[k] for k in HASHES)]:
        require(re.fullmatch("[0-9A-F]{64}", hash_value), "invalid SHA-256")
    for product in PRODUCTS:
        require(versions[product, 1] == versions[product, 3] != versions[product, 2], product + " rollback")
    require(len(set(versions.values())) == 2 * len(PRODUCTS), "unexpected duplicate between products")
    return versions


def resources(rows, summary, key, label, limit):
    series = [r[key] for r in rows]
    peak = max(series)
    value = {"peak": peak, "last": series[-1]}
    if len(series) >= 96:
        baseline = median(series[32:64])
        final = median(series[-32:])
        delta = final - baseline
        value.update(baseline=baseline, end=final, delta=delta)
        require(delta <= limit, key + " growth")
        if summary:
            growth = summary["privateGrowth"] * MIB if key == "Private" else summary["handleGrowth"]
            require(growth == delta and summary["peak" + label] == peak and
                    summary["baseline" + label] == baseline and summary["final" + label] == final,
                    key + " sample summary")
    return value


def check(rows, header, summary, distribution=None):
    versions = check_header(header)
    require(rows, "no completed batch")
    if summary:
        require(summary["status"] == "passed", str(summary))
    seen = set()
    outcomes = Counter()
    start = utc(header["startUtc"])
    gap = previous = 0
    measurements = samples = 0
    times = {"MaxBatchMs": 0, "MaxRecoveryMs": 0, "MaxCancelMs": 0}
    for i, row in enumerate(rows):
        batch = UUID(row["key"])
        case = CASES[i % len(CASES)]
        product = tuple(PRODUCTS)[(i // len(CASES)) % len(PRODUCTS)]
        require(row["pid"] == header["pid"] and row["batch"] == i+1 and batch not in seen, f"batch {i+1}")
        require(row["product"] == product and (row["version"], row["kind"]) == case, f"case {i+1}")
        m, s, fault_m, fault_s = PRODUCTS[product]
        ok, outside, faults, _ = OUTCOMES[case[1]]
        outcomes.update(dict(zip(STATES, OUTCOMES[case[1]])))
        measurements += m * (ok + outside) + fault_m * faults
        samples += s * (ok + outside) + fault_s * faults
        require(row["Measurements"] == measurements and row["Samples"] == samples, f"data count {i+1}")
        require(row["Reports"] == 4*(i+1) and row["ReviewOnly"] == outcomes["异常"] + outcomes["已取消"],
                f"report {i+1}")
        require(0 < row["Private"] <= 512*MIB and 0 < row["Handles"] <= 1024, f"resource peak {i+1}")
        if case[1] != "cancel":
            require(row["MaxCancelMs"] == times["MaxCancelMs"], f"unexpected cancellation at {i+1}")
        if i % len(CASES) not in (1, 5, 7):
            require(row["MaxRecoveryMs"] == times["MaxRecoveryMs"], f"unexpected recovery at {i+1}")
        for k in times:
            require(math.isfinite(row[k]) and row[k] >= times[k], f"non-monotonic {k} {i+1}")
            times[k] = row[k]
        require(0 < times["MaxBatchMs"] <= 1000*row["elapsed"] and
                times["MaxRecoveryMs"] <= 15000 and times["MaxCancelMs"] <= 5000 and
                (i < 1 or times["MaxRecoveryMs"] > 0) and (i < 4 or times["MaxCancelMs"] > 0), f"timing {i+1}")
        gap = max(gap, row["elapsed"] - previous)
        require(row["elapsed"] > previous and
                abs((utc(row["utc"]) - start).total_seconds() - row["elapsed"]) < 60,
                f"non-monotonic or inconsistent timing at {i+1}")
        previous = row["elapsed"]
        seen.add(batch)
    require(gap < 60, "unplanned gap in completion times")
    n = len(rows)
    counts = dict(Counter(x["product"] for x in rows))
    values = {"batches": n, "by_product": counts, "serials": 4*n, "elapsed_s": round(previous, 2),
              "max_completion_interval_s": round(gap, 3), "review_only": rows[-1]["ReviewOnly"],
              "max_cancel_ms": times["MaxCancelMs"], "max_recovery_ms": times["MaxRecoveryMs"],
              "measurements": measurements, "samples": samples, "states": outcomes,
              "Private": resources(rows, summary, "Private", "Bytes", 128*MIB),
              "Handles": resources(rows, summary, "Handles", "Handles", 64)}
    if summary:
        require(n >= 96 and n % 32 == 0 and n >= header["target"], "insufficient cycles")
        require(summary["mode"] == header["mode"] and summary["startUtc"] == header["startUtc"], "different run")
        require(summary["Batches"] == n and summary["unique"] == 4*n and summary["Counts"] == counts and
                summary["States"] == dict(outcomes), "outcome totals")
        for k in ("Reports", "ReviewOnly", "Measurements", "Samples", *times):
            require(summary[k] == rows[-1][k], "summary " + k)
        maxima = summary["Maxima"]
        require(maxima.keys() == TOLERANCES.keys(), "missing comparison")
        for k, tolerance in TOLERANCES.items():
            require(0 <= maxima[k] <= tolerance, "reference error " + k)
        require(0 <= summary["elapsed"] - previous < 60 and summary["replaySeconds"] > 0 and
                all(v > 0 for v in times.values()), "no replay or inconsistent timing")
        if any("PackageId" in entry for entry in header["versions"]):
            require(0 < summary.get("auditSeconds", 0) < 1800, "missing independent report audit")
        if header["mode"] == "soak":
            elapsed = (utc(rows[-1]["utc"]) - start).total_seconds()
            require(min(previous, elapsed) >= header["number"] * 3600, "insufficient duration")
        else:
            require(n == header["number"], "extra stress cycles")
    if distribution is not None:
        values["release"] = check_distribution(distribution, header, versions)
    values["status"] = "verified" if summary else "in progress"
    return values


def review_text(text, live, distribution=None):
    lines = text.splitlines(keepends=True)
    if live and lines and not lines[-1].endswith("\n"):
        lines.pop()  # Writer may be flushing the current line.
    require(lines, "missing journal header")
    header = json.loads(lines[0])
    rows = [json.loads(s) for s in lines[1:]]
    summary = rows.pop() if rows and "status" in rows[-1] else None
    require(summary or live, "no final report")
    return check(rows, header, summary, distribution)


def review(path, live, distribution=None):
    return review_text(path.read_text(encoding="utf-8-sig"), live, distribution)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", type=Path, default=Path("build/validation/products-soak.jsonl"))
    parser.add_argument("--live", action="store_true", help="allow missing final summary while collecting")
    parser.add_argument("--distribution", type=Path, help="match both shipped applications, four frozen packages and editable projects")
    args = parser.parse_args()
    print(json.dumps(review(args.path, args.live, args.distribution), ensure_ascii=False))
