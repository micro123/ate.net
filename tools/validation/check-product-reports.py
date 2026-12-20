"""Read-only cross-check for signed-off, simulated M28 reports. No JS or test host is run."""
import argparse
from collections import Counter
import csv
from hashlib import sha256
from html import unescape
import json
from pathlib import Path
import re
import time
from uuid import UUID


def require(ok, message):
    if not ok:
        raise ValueError(message)


def unbox(fields):
    return {key: v["value"] for key, v in fields.items()}


def check_station(root, plan, station, seen, totals):
    slot, serial = station["Id"], station["Serial"]
    folder = root / "reports" / slot
    report = json.loads((folder / "result.json").read_bytes())
    record = report["Result"]
    run_id = record["StationRunId"]
    require(record["StationId"] == slot and record["DutId"] == serial and
            record["CampaignId"] == plan["Batch"] and record["PlanVersion"] == plan["Version"] and
            record["Simulation"] and record["Purpose"] == "Simulation" and
            unbox(record["Inputs"]) == {"sourceHash": plan["Digest"], "project": plan["Project"]},
            "identity or simulation flag")
    require(record["PlanId"] == "script-bench" and run_id not in seen, "unexpected or repeated run")
    require(serial.upper() not in seen, "repeated serial")
    seen.update([run_id, serial.upper()])
    verdict = "Fail" if "-OUT-" in serial else "Pass"
    state = "Cancelled" if "-WAIT-" in serial else "Error" if "-ERR-" in serial else "Completed"
    complete = state == "Completed"
    require(record["State"] == state and record["EvidenceComplete"] == complete and
            record["Verdict"] == (verdict if complete else "Indeterminate"), "final outcome")
    document = (folder / "report.html").read_text(encoding="utf-8-sig")
    header = dict(re.findall(r"<dt>([^<]+)</dt><dd>([^<]+)</dd>", document))
    expected = {"DUT": serial, "工位": slot, "运行": run_id, "计划摘要": record["PlanHash"],
                "流程": "script-bench / " + str(plan["Version"]), "执行": state, "判定": record["Verdict"],
                "证据完整": str(complete), "模拟设备": "True", "运行用途": "Simulation"}
    require(all(header[k] == v for k, v in expected.items()) and plan["Digest"] in document, "HTML header")
    rendered = re.findall(r"<tr><td>main/test /main\[(\d+)] #1</td><td>([^<]+)</td>"
                          r"<td>([^<]+)</td><td>(.*?)</td><td>[^<]+</td></tr>", document, re.S)
    require(len(rendered) == len(record["Steps"]), "HTML row count")
    manifest = report["Manifest"]
    require(manifest["StationRunId"] == run_id, "manifest identity")
    waves = {a["ArtifactId"]: a for a in manifest["Artifacts"] if a["Descriptor"]["Kind"] == "RawDevice"}
    failures = 0
    with (folder / "measurements.csv").open(encoding="utf-8-sig", newline="") as stream:
        table = csv.DictReader(stream)
        for index, step in enumerate(record["Steps"]):
            outputs = step["Outputs"]
            inv = step["Invocation"]
            number, status, decision, text = rendered[index]
            require(number == str(index) and status == step["State"] and decision == step["Verdict"], "HTML step")
            require(inv["StationRunId"] == run_id and inv["StationId"] == slot and inv["DutId"] == serial and
                    inv["IterationPath"] == f"/main[{index}]", "step identity")
            parts = [unescape(x) for x in text.split("<br>") if x]
            require(len(parts) == len(outputs), "HTML output count")
            for key in outputs or [""]:
                cell = next(table)
                require(cell["DutId"] == serial and cell["RunId"] == run_id and cell["StationId"] == slot and
                        cell["InvocationId"] == inv["InvocationId"] and cell["Iteration"] == inv["IterationPath"] and
                        cell["PlanHash"] == record["PlanHash"] and cell["PlanVersion"] == str(plan["Version"]) and
                        cell["State"] == status and cell["Verdict"] == decision and cell["Port"] == key,
                        f"CSV step {index} / {key}")
                if not key:
                    require(cell["Value"] == "null" and not complete and decision == "NotEvaluated", "stale result")
                    continue
                value, field = cell["Value"], outputs[key]
                require((float(value) == field["value"] if field["kind"] == "Number" else value == str(field["value"]))
                        and cell["Unit"] == field.get("unit", ""), "JSON/CSV " + key)
                require((key + ": " + value + " " + cell["Unit"]).rstrip() in parts, "HTML/CSV " + key)
            if outputs:
                m = unbox(outputs)
                passed = m["low"] <= m["value"] <= m["high"]
                require(decision == ("Pass" if passed else "Fail"), "measurement limits")
                failures += int(not passed)
                totals["measurements"] += 1
                if "wave" in m:
                    wave = waves.pop(m["wave"])
                    signal = wave["Descriptor"]
                    require(signal["Invocation"] == inv and signal["Source"] == "ScriptFloat64LE/v1" and
                            signal["DeviceSource"]["PhysicalId"] == "SIMULATED:js-" + slot, "wave association")
                    raw = (root / "data" / "content" / (UUID(m["wave"]).hex + ".bin")).read_bytes()
                    count = int(unbox(signal["Metadata"])["sampleCount"])
                    require(len(raw) == wave["Length"] == count * 8 and
                            sha256(raw).hexdigest().upper() == wave["Sha256"], "raw sample digest")
                    totals["samples"] += count
        require(next(table, None) is None and not waves, "unmatched CSV row or trace")
    require((failures > 0) == ("-OUT-" in serial), "inconsistent failure")
    totals[record["Verdict"] if complete else state] += 1
    totals["reports"] += 1


def read_signed_batch(root, packages=None):
    operation = (root / "operation.json").read_bytes()
    plan = json.loads(operation)
    receipt = json.loads((root / "review.json").read_bytes())
    stations = plan["Stations"]
    require(UUID(plan["Batch"]).hex == root.name and len(stations) == 4 and
            sorted(s["Id"] for s in stations) == list("ABCD") and
            receipt["Package"] == plan["Digest"] and receipt["Stations"] == stations, "sign-off " + root.name)
    # Older Windows/1 and Windows/2 receipts only had the source digest.
    if packages or {"BatchId", "StationProfileHash", "PackageId"}.intersection(receipt):
        require(receipt.get("BatchId") == plan["Batch"] and "StationProfileHash" in receipt and
                receipt["StationProfileHash"] is None and
                re.fullmatch("[0-9A-F]{64}", receipt.get("PackageId", "")), "sign-off identity " + root.name)
        if packages:
            require(receipt["PackageId"] == packages.get((plan["Project"], plan["Version"])),
                    "sign-off package " + root.name)
    return plan, operation


def read_admissions(history):
    # Only after Runner has exited. It opens each project ledger exclusively before accepting a batch.
    batches = {}
    seen = set()
    for path in (history / "admissions").glob("*.jsonl"):
        raw = path.read_bytes()
        require(raw.endswith(b"\n"), "truncated admission")
        for line in raw.splitlines():
            item = json.loads(line)
            entry = item["Entry"]
            key = UUID(entry["Batch"]).hex
            project = entry["Project"].upper()
            require(path.stem == sha256(project.encode()).hexdigest().upper(), "wrong admission ledger")
            require(key not in batches, "repeated admission " + key)
            plan, operation = read_signed_batch(history / key)
            require(sha256(operation).hexdigest().upper() == item["Checksum"] and plan == entry,
                    "inconsistent admission " + key)
            for station in entry["Stations"]:
                pair = project, station["Serial"].upper()
                require(pair not in seen, "duplicate serial within project")
                seen.add(pair)
            batches[key] = entry
    require(batches and set(batches) == {p.parent.name for p in history.glob("*/operation.json")}
            == {p.parent.name for p in history.glob("*/review.json")}, "unmatched batch or receipt")
    return batches


def package_ids(header):
    ids = {(p["Name"], p["Version"]): p["PackageId"] for p in header["versions"] if "PackageId" in p}
    require(not ids or len(ids) == len(header["versions"]), "incomplete package identities")
    return ids


def match_journal(batches, journal, history):
    # This can run during the harness's history replay after Runner exits. It cannot certify duration.
    header, *rows = [json.loads(line) for line in journal.read_bytes().splitlines()]
    if rows and "status" in rows[-1]:
        require(rows.pop()["status"] == "passed", "failed execution")
    versions = {(p["Name"], p["Version"]): p["Digest"] for p in header["versions"]}
    packages = package_ids(header)
    keys = [UUID(row["key"]).hex for row in rows]
    require(len(batches) == len(keys) >= header["target"] and set(batches) == set(keys), "ledger batch list")
    for number, (key, row) in enumerate(zip(keys, rows), 1):
        entry = batches[key]
        name, version = row["product"], row["version"]
        require(row["pid"] == header["pid"] and row["batch"] == number and
                (entry["Project"], entry["Version"], entry["Digest"]) == (name, version, versions[name, version]),
                "ledger version " + key)
        if packages:
            receipt = json.loads((history / key / "review.json").read_bytes())
            require(receipt.get("BatchId") == entry["Batch"] and receipt.get("PackageId") == packages[name, version],
                    "ledger package " + key)
        marker = f'-{header["mode"].upper()}{number:06d}-'
        require(all(marker in part["Serial"] for part in entry["Stations"]), "ledger serial " + key)


def validate(folders, seen=None, packages=None):
    totals = Counter()
    if seen is None:
        seen = set()
    for root in folders:
        plan, _ = read_signed_batch(root, packages)
        for station in plan["Stations"]:
            try:
                check_station(root, plan, station, seen, totals)
            except Exception as error:
                raise ValueError(f"{root.name} {station['Serial']}: {error}") from error
        totals["batches"] += 1
    require(totals["batches"] > 0, "no closed batches")
    return totals


def follow(journal, validation_root=None):
    # The acceptance harness owns its temporary tree. Only open files in a batch after its
    # completion record has been flushed. This never opens a TestDataStore or obtains a writer lock.
    totals = Counter()
    seen = set()
    # --results can relocate the journal while Ate.Checks still owns the batch
    # directories under build/validation. Keep lookup scoped to the requested root.
    search_root = journal.parent if validation_root is None else validation_root
    require(search_root.is_dir(), "validation root does not exist")
    root = header = None
    position = 0
    activity = time.monotonic()
    while True:
        with journal.open("rb") as stream:
            stream.seek(position)
            lines = stream.readlines()
        if lines and not lines[-1].endswith(b"\n"):
            lines.pop()
        if not lines:
            require(time.monotonic() - activity < 900, "no new batches or summary for 15 minutes")
            # A short stress run can finish replay and remove the last batch in under two seconds.
            near_end = header and header["mode"] == "stress" and totals["batches"] >= header["target"] - 1
            time.sleep(0.2 if near_end else 2)
            continue
        activity = time.monotonic()
        for line in lines:
            position += len(line)
            row = json.loads(line)
            if header is None:
                header = row
                require(header["mode"] in ("soak", "stress"), "journal type")
                packages = package_ids(header)
                continue
            if "status" in row:
                require(row["status"] == "passed" and row["Batches"] == totals["batches"] and
                        row["unique"] == totals["reports"] and row["States"] == {
                            "合格": totals["Pass"], "超限": totals["Fail"],
                            "异常": totals["Error"], "已取消": totals["Cancelled"]}, "final totals")
                return totals
            require(row["batch"] == totals["batches"] + 1 and row["pid"] == header["pid"], "unexpected session")
            key = UUID(row["key"]).hex
            if root is None:
                matches = list(search_root.glob("simulation-*/line/" + key + "/operation.json"))
                require(len(matches) == 1, "start --follow while this endurance run is still collecting reports")
                root = matches[0].parent.parent
            totals.update(validate([root / key], seen, packages))
            for counter in ("reports", "samples", "measurements"):
                require(totals[counter] == row[counter.title()], f"{key} {counter}")
            if totals["batches"] == 1 or totals["batches"] % 160 == 0:
                print("Checking reports", dict(totals), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("batches", type=Path, nargs="*", help="completed example batch directories containing review.json")
    parser.add_argument("--follow", type=Path, help="read new batches from an active M28 journal until its summary")
    parser.add_argument("--validation-root", type=Path,
                        help="simulation directory parent for --follow (defaults to the journal directory)")
    parser.add_argument("--admissions", type=Path, help="check the closed example data root only after Runner exits")
    parser.add_argument("--journal", type=Path, help="match --admissions to a soak or stress batch list")
    parser.add_argument("--reports", action="store_true", help="also verify every signed-off report in --admissions")
    args = parser.parse_args()
    if args.validation_root and not args.follow:
        parser.error("--validation-root requires --follow")
    if (args.journal or args.reports) and not args.admissions:
        parser.error("--journal and --reports require --admissions")
    if sum(map(bool, (args.batches, args.follow, args.admissions))) != 1:
        parser.error("supply completed directories, one --follow journal, or a closed --admissions data root")
    if args.admissions:
        batches = read_admissions(args.admissions)
        if args.journal:
            match_journal(batches, args.journal, args.admissions)
        result = {"batches": len(batches), "serials": len(batches)*4,
                  "projects": Counter(b["Project"] for b in batches.values())}
        if args.reports:
            totals = validate(args.admissions / key for key in batches)
            require(totals["reports"] == result["serials"], "missing station reports")
            result.update(totals)
        print(json.dumps(result))
    else:
        print(json.dumps(follow(args.follow, args.validation_root) if args.follow else validate(args.batches)))
