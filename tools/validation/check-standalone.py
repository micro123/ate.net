"""Exercise just the trusted Runner and example ZIPs on Windows, without building or loading Studio."""
import argparse
import asyncio
from contextlib import asynccontextmanager
from hashlib import sha256
import json
from pathlib import Path
from runpy import run_path
import subprocess
import tempfile
from uuid import UUID
from zipfile import ZipFile


HERE = Path(__file__).resolve().parent
install = run_path(str(HERE.parent / "deploy.py"))["install"]
reports = run_path(str(HERE / "check-product-reports.py"))
validate = reports["validate"]
read_admissions = reports["read_admissions"]
PRODUCTS = [
    ("Converter", "PWR", "ABCD", "tiles"), ("Temperature", "TMP", "BCDA", "rows"),
    ("DigitalIO", "DIO", "CADB", "tiles"), ("Amplifier", "AMP", "DCBA", "rows"),
]
NORMAL = ["OK"] * 4
BATCHES = [["OK", "OUT", "ERR", "OK"], NORMAL, ["WAIT"] * 4, NORMAL]
STATES = {"OK": "合格", "OUT": "超限", "ERR": "异常", "WAIT": "已取消"}


def require(ok, why):
    if not ok:
        raise ValueError(why)


@asynccontextmanager
async def session(exe, history):
    process = await asyncio.create_subprocess_exec(
        exe, "--session", history, cwd=exe.parent, creationflags=subprocess.CREATE_NO_WINDOW,
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE)

    async def request(action, expected=True, **args):
        message = json.dumps({"Action": action, **args}, ensure_ascii=False)
        process.stdin.write((message + "\n").encode())
        await process.stdin.drain()
        line = await asyncio.wait_for(process.stdout.readline(), 45)
        require(line, f"unexpected Runner exit during {action}")
        state = json.loads(line)
        require(state["Ok"] == expected, f'{action}: {state["Status"]} {state["Error"]}')
        return state

    try:
        require(not (await request("status"))["Loaded"], "not a new session")
        yield request
        await request("exit")
        require(await asyncio.wait_for(process.wait(), 10) == 0, "Runner exit code")
    finally:
        process.stdin.close()
        if process.returncode is None:
            process.kill()
            await process.wait()


async def prepare(request, serials):
    scan = await request("scan", Serials=serials)
    require(scan["Serials"] == serials and not scan["Running"] and scan["NeedsCheck"], "scan")
    require(not (await request("start", False))["Running"], "started without checking")
    require("确认虚拟台架和运行包版本" in scan["Prompt"], "first check")
    require("核对四个模拟件编号" in (await request("confirm"))["Prompt"], "second check")
    ready = await request("confirm")
    require(not ready["NeedsCheck"] and not ready["Running"], "unexpected start")


async def cancel(request, history, closed):
    # WAIT holds the first virtual operation for five seconds. Wait for a new store before cancelling.
    deadline = asyncio.get_running_loop().time() + 15
    while not any(p.parents[1] not in closed for p in history.glob("*/data/store.id")):
        require(asyncio.get_running_loop().time() < deadline, "no active batch to cancel")
        await asyncio.sleep(.1)
    await asyncio.sleep(.4)
    require((await request("status"))["Running"], "cancel missed active batch")
    await request("cancel")


async def run_product(exe, history, closed, package, product, package_ids):
    name, prefix, order, layout = product
    original = package.read_bytes()
    release = json.loads(original)["Release"]
    require(release["Name"] == name and release["Version"] == 1, "example identity")
    def matches(reply):
        return reply["Digest"] == release["Digest"] and (
            not package_ids or reply.get("PackageId") == package_ids[name, 1])

    batches = [[f"{prefix}-{n:02}-{case}-{slot}" for slot, case in zip("ABCD", marks)]
               for n, marks in enumerate(BATCHES, 1)]
    single = history.parent / "unattended"
    p = await asyncio.create_subprocess_exec(exe, "--run", package, single, *batches[0],
                                             cwd=exe.parent, creationflags=subprocess.CREATE_NO_WINDOW,
                                             stderr=asyncio.subprocess.DEVNULL)
    try:
        require(await asyncio.wait_for(p.wait(), 15) == 2 and not single.exists(), "unattended execution accepted")
    finally:
        if p.returncode is None:
            p.kill()
            await p.wait()
    async with session(exe, history) as request:
        loaded = await request("load", Path=str(package))
        require(loaded["Loaded"] and not loaded["Running"] and matches(loaded) and
                loaded["Prefix"] == prefix + "-" and loaded["Order"] == order and
                loaded["Layout"] == layout and loaded["Unique"], f"{name} operator settings")
        package.unlink()  # Only the disposable copy, never the original ZIP or loose packages.
        for ids, modes in zip(batches, BATCHES):
            await prepare(request, ids)
            require((await request("start"))["Running"], "not running")
            if "WAIT" in modes:
                await cancel(request, history, closed)
            result = await request("wait")
            require(result["Finished"] and result["ReceiptPending"] and result["Serials"] == ids and
                    matches(result), "batch result")
            require([s.split()[0] for s in result["States"]] == [STATES[m] for m in modes], str(result["States"]))
            require((await request("next", False))["ReceiptPending"], "missing receipt")
            require(not (await request("review"))["ReceiptPending"], "unsaved review")
            folder = Path(result["LastDirectory"]).resolve()
            require(folder.parent == history and folder not in closed, "unexpected batch directory")
            closed.append(folder)
            require(not (await request("next"))["Finished"], "cannot advance")
    package.write_bytes(original)
    async with session(exe, history) as request:
        require(matches(await request("load", Path=str(package))), "package after restart")
        for ids in batches:
            await prepare(request, [s.lower() for s in ids])
            await request("start")
            duplicate = await request("wait", False)
            require(duplicate["LastDirectory"] is None and "先前已接纳" in duplicate["Status"], "reused serial")
    print(name, "mixed, recovery, cancellation, recovery and rejection after restart passed", flush=True)


def check_mismatches(root, package_ids):
    # These are fresh scratch reports. Restore each byte change before testing the next independent case.
    def reject(path, needle, replacement, ledger=False):
        original = path.read_bytes()
        changed = original.replace(needle, replacement, 1)
        require(changed != original, "missing expected test input in " + path.name)
        try:
            path.write_bytes(changed)
            try:
                if ledger:
                    read_admissions(root.parent)
                else:
                    validate([root], packages=package_ids)
            except ValueError:
                return
            raise ValueError("mismatch accepted in " + path.name)
        finally:
            path.write_bytes(original)

    for filename in ("review.json", "operation.json"):
        reject(root / filename, b"PWR-01-OK-A", b"PWR-01-OUT-A")
    if package_ids:
        receipt = root / "review.json"
        review = json.loads(receipt.read_bytes())
        reject(receipt, review["BatchId"].encode(), b"00000000-0000-0000-0000-000000000000")
        reject(receipt, review["PackageId"].encode(), package_ids["Temperature", 1].encode())
        reject(receipt, b'"StationProfileHash":null', b'"StationProfileHash":"unexpected"')
    folder = root / "reports" / "A"
    reject(folder / "measurements.csv", b'"value","9"', b'"value","8"')
    reject(folder / "report.html", b"unit: V<br>", b"unit: mV<br>")
    reject(folder / "report.html", b"<dd>Pass</dd>", b"<dd>Fail</dd>")
    reject(folder / "result.json", b'"Verdict":"Pass"', b'"Verdict":"Fail"')
    reject(folder / "result.json", b'"Simulation":true', b'"Simulation":false')
    manifest = json.loads((folder / "result.json").read_bytes())["Manifest"]
    wave = next(a for a in manifest["Artifacts"] if a["Descriptor"]["Kind"] == "RawDevice")
    path = root / "data" / "content" / (UUID(wave["ArtifactId"]).hex + ".bin")
    reject(path, path.read_bytes()[:8], b"01234567")
    ledger = next((root.parent / "admissions").glob("*.jsonl"))
    data = ledger.read_bytes()
    first = data.splitlines(keepends=True)[0]
    reject(ledger, b'"Checksum":"', b'"Checksum":"0', ledger=True)
    reject(ledger, first, first + first, ledger=True)
    reject(ledger, data, data[:-1], ledger=True)


async def check_admissions(exe, packages, history, scratch, package_ids):
    # Reproduce the case "admitted, no report" using a disposable copy of just the serial ledgers.
    # The result store containing the 16 primary batches is never altered by this test.
    ledgers = scratch / "admissions"
    ledgers.mkdir(parents=True)
    entries = read_admissions(history)
    require(len(entries) == 16, "wrong ledger count")
    for path in (history / "admissions").glob("*.jsonl"):
        (ledgers / path.name).write_bytes(path.read_bytes())

    checked = []
    rejected = 0
    async with session(exe, scratch) as request:
        for name, prefix, *_ in PRODUCTS:
            await request("load", Path=str(packages / (name + "-v1.atepkg")))
            fresh = [f"{prefix}-RECOVER-OK-{slot}" for slot in "ABCD"]
            for entry in entries.values():
                if entry["Project"] != name:
                    continue
                for station in entry["Stations"]:
                    # Rotate station and case. Three fresh units must not be reserved on rejection.
                    serial = station["Serial"]
                    mixed = fresh.copy()
                    mixed["DABC".index(station["Id"])] = serial.lower()
                    await prepare(request, mixed)
                    await request("start")
                    result = await request("wait", False)
                    require(result["LastDirectory"] is None and result["NeedsCheck"] and
                            "先前已接纳" in result["Status"] and serial in result["Status"], "lost reservation")
                    rejected += 1
            await prepare(request, fresh)
            await request("start")
            done = await request("wait")
            require(done["Finished"] and done["ReceiptPending"] and done["Serials"] == fresh and
                    all(state.startswith("合格") for state in done["States"]), "replacement failed")
            await request("review")
            await request("next")
            checked.append(Path(done["LastDirectory"]))
    require(rejected == 64 and set(scratch.iterdir()) == {ledgers, *checked}, "unexpected batch after restart")
    require(validate(checked, packages=package_ids) ==
            {"batches": 4, "reports": 16, "Pass": 16, "measurements": 460, "samples": 14592},
            "replacement reports")
    print("Admission-only restart: 64 individual serials rejected on shifted stations, 16 fresh units passed")


async def check(distribution, root, recovery):
    exe = install(root / "运行工具", distribution / "Ate.Runner-win-x64.zip")
    packages = root / "运行包"
    packages.mkdir()
    current = json.loads((exe.parent / "ate-release.json").read_bytes())["format"] == "ATE.NET/Host/3"
    package_ids = {}
    with ZipFile(distribution / "Ate.VirtualProducts.zip") as z:
        for name, *_ in PRODUCTS:
            filename = name + "-v1.atepkg"
            data = z.read("packages/" + filename)
            (packages / filename).write_bytes(data)
            if current:
                package_ids[name, 1] = sha256(data).hexdigest().upper()
    require(not any(root.rglob("*.js")) and not any(root.rglob("Ate.Studio.*")), "development files")
    history = root / "四站记录"
    closed = []
    for product in PRODUCTS:
        await run_product(exe, history, closed, packages / (product[0] + "-v1.atepkg"), product, package_ids)
    require({p.parent for p in history.glob("*/operation.json")} == set(closed), "unmatched batch")
    totals = validate(closed, packages=package_ids)
    require(totals == {"batches": 16, "reports": 64, "Pass": 40, "Fail": 4, "Error": 4, "Cancelled": 16,
                       "measurements": 1296, "samples": 41152}, str(totals))
    if recovery:
        await check_admissions(exe, packages, history, root / "reopened", package_ids)
    check_mismatches(closed[0], package_ids)
    require(validate(closed, packages=package_ids) == totals and len(read_admissions(history)) == 16,
            "scratch reports not restored")
    print(f"Rejected {11 if current else 8} report/receipt and 3 ledger inconsistencies")
    return totals


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--distribution", type=Path, default=Path("build/managed/publish"),
                        help="trusted local directory with Ate.Runner-win-x64.zip and Ate.VirtualProducts.zip")
    parser.add_argument("--recovery", action="store_true", help="reopen a ledger-only copy without the original reports")
    args = parser.parse_args()
    scratch = Path("build/validation").resolve()
    scratch.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="samples-", dir=scratch) as work:
        result = asyncio.run(check(args.distribution.resolve(), Path(work), args.recovery))
    print("Validated standalone examples", json.dumps(result))
