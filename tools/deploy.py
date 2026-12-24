"""Package and switch local, trusted ATE.NET installations. Python 3.10+ tooling only."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
import time
import zipfile

PUBLISH = Path(__file__).resolve().parents[1] / "build/managed/publish"
MANIFEST = "ate-release.json"
GUI_INSTALL = "gui-automation.install.json"
GUI_MANIFEST = "component.json"
PANEL_INSTALL = "panel-simulator.install.json"
PANEL = "Ate.PanelSimulator"
PANEL_MANAGED = {PANEL, "SimpleSharp.Core", "SimpleSharp.Gui", "SimpleSharp.Gui.Platform",
                 "SimpleSharp.Gui.Automation", "SimpleSharp.Gui.Automation.Protocol"}
GUI_FILES = {"Ate.GuiAutomation.Runtime.dll", "SimpleSharp.Gui.Automation.Client.dll",
             "SimpleSharp.Gui.Automation.Protocol.dll", "SimpleSharp.TestEngine.Gui.dll", "LICENSE.txt"}
APPS = ("Ate.Studio", "Ate.Runner")
HEADLESS = "Ate.Runner.Headless"
HOSTS = (*APPS, HEADLESS)
PORTABLE = "ATE.NET/Host/3"
RIDS = ("win-x64", "linux-x64", "linux-arm64")
NATIVE = set(("brotlicommon brotlidec bz2 freetype harfbuzz icudt78 icuuc78 libpng16 "
              "libsharpyuv libwebp libwebpdemux simple_sharp_media simple_sharp_native z").split())
# The newer Windows desktop toolchain links libpng to zlib1 and builds
# SimpleSharp without ICU. Both profiles are exact sets, never mixed.
NATIVE_NO_ICU = (NATIVE - {"icudt78", "icuuc78", "z"}) | {"zlib1"}
PREVIOUS = "ATE.NET/Windows/1"
CURRENT = "ATE.NET/Windows/2"
LEGACY_BASE = set("Acornima Ate.Engine Jint SimpleSharp.Core SimpleSharp.Gui SimpleSharp.Gui.Platform SimpleSharp.TestEngine".split())
LEGACY_EXTRA = set(("SimpleSharp.Communication SimpleSharp.Data SimpleSharp.Data.Analysis SimpleSharp.Data.Pipeline "
                    "SimpleSharp.Gui.Charts SimpleSharp.Gui.Charts.Common SimpleSharp.TestEngine.Analysis "
                    "SimpleSharp.TestEngine.Communication SimpleSharp.Values").split())
BASE = LEGACY_BASE | set(("Ate.Controls SimpleSharp.Data SimpleSharp.Data.Analysis SimpleSharp.Data.Pipeline "
                          "SimpleSharp.Gui.RuntimeDsl").split())
EXTRA = LEGACY_EXTRA | set(("SimpleSharp.Communication.Serial System.IO.Ports ClosedXML ClosedXML.Parser "
                            "DocumentFormat.OpenXml DocumentFormat.OpenXml.Framework ExcelNumberFormat "
                            "RBush.Signed SixLabors.Fonts System.IO.Packaging").split())
ROSLYN = {"Microsoft.CodeAnalysis.Common", "Microsoft.CodeAnalysis.CSharp"}
DESKTOP_ADAPTERS = {"Ate.Desktop.Instruments", "Ate.Instruments.Fy3900", "Ate.Instruments.Zus"}
SHARED_RESULTS = {"SimpleSharp.Communication.Simulation", "SimpleSharp.TestEngine.Results"}
MEASUREMENT = {"SimpleSharp.Gui.Measurement"}
AUTHORING = {"SimpleSharp.Scripting.CSharp", "SimpleSharp.Gui.CodeEditor",
             "SimpleSharp.TestEngine.CodeGen", "SimpleSharp.TestEngine.Simulation"}
ASSEMBLIES = {"RBush.Signed": "RBush", "Microsoft.CodeAnalysis.Common": "Microsoft.CodeAnalysis"}
MAX = 64 * 1024 * 1024
STUDIO_MAX = 80 * 1024 * 1024


def require(ok, message):
    if not ok:
        raise ValueError(message)


def libraries(app, profile=CURRENT, controls=True):
    require(app in APPS, "unknown app")
    if profile == PREVIOUS:
        return (LEGACY_BASE | {app} | (LEGACY_EXTRA if app == APPS[0] else set()) |
                ({"Ate.Controls"} if controls else set()))
    require(profile == CURRENT, "unsupported release format")
    return BASE | {app} | (EXTRA if app == APPS[0] else set())


def files(app, profile=CURRENT, controls=True):
    managed = {ASSEMBLIES.get(d, d) for d in libraries(app, profile, controls)}
    return ({name + ".dll" for name in managed | NATIVE} |
            {app + ext for ext in (".exe", ".deps.json", ".runtimeconfig.json")} |
            {"SimpleSharp.Gui.Pinyin-LICENSE.txt"})


def encode(obj):
    return (json.dumps(obj, sort_keys=True, indent=2, ensure_ascii=True) + "\n").encode()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def desktop_data_directory(app):
    return "<local-app-data>/Ate.Net/" + ("Runner/" if app == APPS[1] else "") + "Simulation"


def checklist(data, app, version, profile=CURRENT):
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version), "invalid release version")
    controls = "Ate.Controls.dll" in data
    expected_files = files(app, profile, controls)
    require(set(data) == expected_files, app + " unexpected or missing runtime files: " +
            ", ".join(sorted(set(data) ^ expected_files)))
    runtime = json.loads(data[app + ".runtimeconfig.json"])["runtimeOptions"]
    framework = runtime["framework"]
    require(runtime["tfm"] == "net10.0" and framework["name"] == "Microsoft.NETCore.App"
            and framework["version"].startswith("10."), "unexpected runtime")
    graph = json.loads(data[app + ".deps.json"])
    deps = sorted(graph["libraries"])
    expected = libraries(app, profile, controls)
    require({d.split("/")[0] for d in deps} == expected and len(deps) == len(expected), "dependency mismatch")
    if profile == CURRENT:
        target = graph["runtimeTarget"]["name"]
        require(target == ".NETCoreApp,Version=v10.0" + ("/win-x64" if app == APPS[0] else ""), "runtime target mismatch")
        runtime_assets = graph["targets"][target]
        require(sorted(runtime_assets) == deps, "target library mismatch")
        for key, assets in runtime_assets.items():
            assembly = key.split("/")[0]
            filename = ASSEMBLIES.get(assembly, assembly) + ".dll"
            entries = assets["runtime"]
            require(len(entries) == 1 and all(path.split("/")[-1] == filename and
                    detail.get("localPath", filename) == filename for path, detail in entries.items()) and
                    not any(assets.get(k) for k in ("native", "runtimeTargets", "resources")),
                    "runtime assets differ for " + key)
    length = sum(map(len, data.values()))
    require(length < (50 * 1024 * 1024 if app == APPS[1] else MAX), "distribution too large")
    return encode({
        "format": profile, "app": app, "version": version, "rid": "win-x64",
        "simulationOnly": True, "runtime": framework, "dependencies": deps,
        "userDirectory": desktop_data_directory(app),
        "bytes": length, "files": {name: {"bytes": len(b), "sha256": digest(b)} for name, b in data.items()}
    })


def entrypoint(app, rid):
    return app + (".exe" if rid == "win-x64" else "")


def check_machine(data, rid):
    if rid == "win-x64":
        offset = int.from_bytes(data[60:64], "little")
        require(data.startswith(b"MZ") and data[offset:offset+6] == b"PE\0\0d\x86", "expected x64 Windows binary")
    else:
        machine = int.from_bytes(data[18:20], "little")
        require(data.startswith(b"\x7fELF\x02\x01") and machine == (183 if rid == "linux-arm64" else 62),
                "wrong Linux binary architecture")


def host_checklist(data, app, version, rid):
    # Windows/1 and Windows/2 retain their own exact file and dependency sets.
    require(app in HOSTS and rid in RIDS, "unknown host or platform")
    require(rid != "linux-arm64" or app == HEADLESS, "unsupported desktop platform")
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version), "invalid release version")
    expected = {app, "Ate.Remote"}
    # Device projects share the same non-GUI runtime on all three hosts. Keep the complete
    # pre-device dependency set readable and reject partial additions in either profile.
    if "Ate.DeviceRuntime.dll" in data:
        expected.update({"Ate.DeviceRuntime", "Ate.Power", "SimpleSharp.Values",
                         "SimpleSharp.Communication", "SimpleSharp.TestEngine.Communication"})
        if "Ate.Instruments.dll" in data:
            expected.add("Ate.Instruments")
    # Hosts with the extracted components use one complete profile. Keep older
    # Host/3 archives installable without accepting mixed or partial sets.
    if "Ate.DeviceSdk.dll" in data:
        require("SimpleSharp.TestEngine.Results.dll" in data, "driver SDK requires the current device host")
        expected.add("Ate.DeviceSdk")
    if "SimpleSharp.TestEngine.Results.dll" in data:
        expected.update(SHARED_RESULTS | {"Ate.DeviceRuntime", "Ate.Instruments"})
        if app != HEADLESS:
            expected.update(MEASUREMENT)
        if app == APPS[0]:
            expected.update(AUTHORING | ROSLYN)
    native = set()
    other = set()
    virtual = set()
    if app == HEADLESS:
        expected.update("Acornima Ate.Engine Jint SimpleSharp.Core SimpleSharp.TestEngine SimpleSharp.Data "
                        "SimpleSharp.Data.Analysis SimpleSharp.Data.Pipeline".split())
    else:
        expected.update(BASE)
        other.add("SimpleSharp.Gui.Pinyin-LICENSE.txt")
        if rid == "win-x64":
            windows = NATIVE_NO_ICU if "zlib1.dll" in data else NATIVE
            if windows == NATIVE_NO_ICU:
                require(b"zlib1.dll" in data.get("libpng16.dll", b"").lower(),
                        "wrong zlib variant for libpng")
                require(not any(b"icuuc78.dll" in data.get(name + ".dll", b"").lower()
                                for name in windows), "ICU dependency missing")
            native.update(name + ".dll" for name in windows)
        else:
            native.add("libsimple_sharp_native.so")
    if app == APPS[0]:
        expected.update(EXTRA)
        # Older Studio archives can have the read-only scope tool alone.
        if "Ate.Instruments.Zus.dll" in data:
            require("Ate.Instruments" in expected, "scope window requires instrument contracts")
            expected.add("Ate.Instruments.Zus")
        if "Microsoft.CodeAnalysis.CSharp.dll" in data:
            expected.update(ROSLYN)
    else:
        expected.add("Ate.Runner.Core")
    if "Ate.Desktop.Instruments.dll" in data or "Ate.Instruments.Fy3900.dll" in data:
        require(app in APPS and "Ate.Instruments" in expected, "manual instruments require the desktop host")
        expected.update(DESKTOP_ADAPTERS | {"SimpleSharp.Communication.Serial", "System.IO.Ports"})
    if "System.IO.Ports" in expected and rid.startswith("linux-"):
        virtual.update({"runtime.native.System.IO.Ports", f"runtime.{rid}.runtime.native.System.IO.Ports"})
        native.add("libSystem.IO.Ports.Native.so")
    manifest = runtime_checklist(data, app, version, rid, expected, native, other, virtual)
    if rid == "win-x64" and app in APPS:
        return encode(json.loads(manifest) | {"userDirectory": desktop_data_directory(app)})
    return manifest


def runtime_checklist(data, app, version, rid, expected, native, other, virtual):
    exe = entrypoint(app, rid)
    metadata = {exe, app + ".runtimeconfig.json", app + ".deps.json"}
    required = {ASSEMBLIES.get(d, d) + ".dll" for d in expected} | native | other | metadata
    require(set(data) == required, app + " unexpected or missing runtime files: " + ", ".join(sorted(set(data) ^ required)))
    for name in native | {exe}:
        check_machine(data[name], rid)
    require((app + ".dll").encode() in data[exe], "entry point targets another application")
    runtime = json.loads(data[app + ".runtimeconfig.json"])["runtimeOptions"]
    framework = runtime["framework"]
    require(runtime["tfm"] == "net10.0" and framework["name"] == "Microsoft.NETCore.App"
            and framework["version"].startswith("10."), "unexpected runtime")
    graph = json.loads(data[app + ".deps.json"])
    target = graph["runtimeTarget"]["name"]
    # The existing Windows Runner publish command uses the Windows apphost
    # with a portable managed dependency graph. Still check the PE architecture.
    require(target == ".NETCoreApp,Version=v10.0/" + rid or
            (app == "Ate.Runner" and rid == "win-x64" and target == ".NETCoreApp,Version=v10.0"),
            "runtime target mismatch")
    deps = sorted(graph["libraries"])
    require({d.split("/")[0] for d in deps} == expected | virtual and len(deps) == len(expected | virtual)
            and sorted(graph["targets"][target]) == deps, "dependency mismatch")
    if "Ate.Engine" in expected:
        engine = next(key for key in deps if key.startswith("Ate.Engine/"))
        sdk = graph["targets"][target][engine].get("dependencies", {}).get("Ate.DeviceSdk")
        require((sdk is None and "Ate.DeviceSdk" not in expected) or
                (isinstance(sdk, str) and f"Ate.DeviceSdk/{sdk}" in deps), "driver SDK dependency differs from the engine")
    if app == APPS[0]:
        studio = next(key for key in deps if key.startswith("Ate.Studio/"))
        editor = graph["targets"][target][studio].get("dependencies", {})
        scope = editor.get("Ate.Instruments.Zus")
        require((scope is None and "Ate.Instruments.Zus" not in expected) or
                (isinstance(scope, str) and f"Ate.Instruments.Zus/{scope}" in deps), "scope dependency differs from Studio")
    host = next(key for key in deps if key.startswith(app + "/"))
    adapters = graph["targets"][target][host].get("dependencies", {}).get("Ate.Desktop.Instruments")
    if DESKTOP_ADAPTERS <= expected:
        key = f"Ate.Desktop.Instruments/{adapters}"
        require(key in deps, "manual instrument dependency differs from desktop host")
        instruments = graph["targets"][target][key].get("dependencies", {})
        for name in ("Ate.Instruments.Fy3900", "Ate.Instruments.Zus"):
            require(f"{name}/{instruments.get(name)}" in deps, "desktop instruments missing " + name)
    else:
        require(adapters is None, "manual instruments not installed")
    if ROSLYN <= expected:
        require({d for d in deps if d.split("/")[0] in ROSLYN} == {d + "/5.6.0" for d in ROSLYN},
                "unexpected Studio compiler version")
    for key, assets in graph["targets"][target].items():
        assembly = key.split("/")[0]
        runtime_files = assets.get("runtime", {})
        filename = ASSEMBLIES.get(assembly, assembly) + ".dll"
        require(not assets.get("runtimeTargets") and not assets.get("resources"), "unexpected extra assets")
        if assembly in virtual:
            require(not runtime_files, "unexpected native package runtime")
        else:
            require(len(runtime_files) == 1 and all(path.split("/")[-1] == filename and
                    detail.get("localPath", filename) == filename for path, detail in runtime_files.items()),
                    "runtime assets differ for " + key)
        ports = f"runtimes/{rid}/native/libSystem.IO.Ports.Native.so"
        require(set(assets.get("native", {})) ==
                ({ports} if assembly == f"runtime.{rid}.runtime.native.System.IO.Ports" else set()),
                "native assets differ for " + key)
    size = sum(map(len, data.values()))
    limit = STUDIO_MAX if app == APPS[0] and ROSLYN <= expected else MAX
    if app == APPS[1] and rid == "win-x64":
        limit = 50 * 1024 * 1024
    require(size < limit, "distribution too large")
    # Physical I/O requires an explicit manual choice on a desktop host.
    tools = {"readOnlyInstruments": ["zus.scope"]} if "Ate.Instruments.Zus" in expected else {}
    if DESKTOP_ADAPTERS <= expected:
        tools["manualInstrumentTests"] = ["signal.dual-generator", "measurement.waveform-recorder"]
    return encode({"format": PORTABLE, "app": app, "version": version, "rid": rid, **tools,
                   "entry": exe, "deployment": "framework-dependent", "simulationOnly": not DESKTOP_ADAPTERS <= expected,
                   "runtime": framework, "dependencies": deps, "bytes": size,
                   "files": {name: {"bytes": len(b), "sha256": digest(b)} for name, b in data.items()}})


def verify(data):
    raw = data.pop(MANIFEST)
    meta = json.loads(raw)
    expected = (host_checklist(data, meta["app"], meta["version"], meta["rid"]) if meta["format"] == PORTABLE
                else checklist(data, meta["app"], meta["version"], meta["format"]))
    # Early Host/3 archives did not record the Windows desktop data directory.
    # Keep those installable for rollback, but never accept an overridden directory.
    if meta["format"] == PORTABLE and "userDirectory" not in meta:
        fields = json.loads(expected)
        fields.pop("userDirectory", None)
        expected = encode(fields)
    require(raw == expected, "release checksum or metadata mismatch")
    data[MANIFEST] = raw
    return meta


def read_archive(path):
    with zipfile.ZipFile(path) as z:
        largest = files(APPS[0]) | {MANIFEST, "Ate.Remote.dll", "Ate.DeviceRuntime.dll", "Ate.DeviceSdk.dll",
                                    "Ate.Power.dll", "Ate.Instruments.dll", "Ate.Instruments.Zus.dll"}
        largest |= {ASSEMBLIES.get(name, name) + ".dll" for name in ROSLYN | SHARED_RESULTS | MEASUREMENT | AUTHORING | DESKTOP_ADAPTERS}
        require(len(z.infolist()) <= len(largest) and sum(i.file_size for i in z.infolist()) <= STUDIO_MAX, "oversize archive")
        require(len(z.namelist()) == len(set(z.namelist())), "duplicate filenames")
        data = {i.filename: z.read(i) for i in z.infolist()}
        preview = json.loads(data[MANIFEST])
        if preview["format"] == PORTABLE and preview["rid"].startswith("linux-"):
            require(z.getinfo(preview["app"]).external_attr >> 16 & 0o111, "missing executable bit")
    meta = verify(data)
    if meta["app"] == APPS[1]:
        require(path.stat().st_size < 25 * 1024 * 1024, "Runner archive too large")
    return data, meta


def verify_revision(data, version):
    # A Git-based package label must identify the actual Release build. Check the Windows
    # ProductVersion resource, including the SDK's source revision, before writing either ZIP.
    # For a local validation build the assembly metadata identifies its base commit.
    # Keep the distinction visible in the manifest without skipping revision checks.
    base = version.removesuffix("-local")
    require(re.fullmatch("[0-9a-fA-F]{7,40}", base), "expected a Git revision with optional -local suffix")
    marker = "ProductVersion\0".encode("utf-16le")
    revisions = {"Ate.": set(), "SimpleSharp.": set()}
    for name, raw in data.items():
        if not name.endswith((".exe", ".dll")):
            continue
        for prefix, ids in revisions.items():
            if not name.startswith(prefix):
                continue
            offset = raw.rfind(marker)
            require(offset >= 0, "missing ProductVersion in " + name)
            start = offset + len(marker)
            text = raw[start:start+512].decode("utf-16le", "replace").lstrip("\0").split("\0", 1)[0]
            match = re.search(r"\+([0-9a-fA-F]{40})$", text)
            require(match, "missing build revision in " + name)
            ids.add(match[1].lower())
    for prefix, ids in revisions.items():
        require(len(ids) == 1, "mixed build revisions for " + prefix + "*")
    host = next(iter(revisions["Ate."]))
    require(host.startswith(base.lower()), "package revision differs from Release binaries")
    return host, next(iter(revisions["SimpleSharp."]))


def collect_host(app, version, rid, publish_root=PUBLISH):
    folder = publish_root / app / ("release_" + rid)
    require(folder.is_dir(), "publish " + app + " for " + rid + " before packaging")
    exe = folder / entrypoint(app, rid)
    if rid.startswith("linux-"):
        require(exe.stat().st_mode & 0o111, "missing executable bit")
    entries = [f for f in folder.rglob("*") if f.is_file() and f.suffix.lower() not in (".xml", ".pdb")]
    data = {f.relative_to(folder).as_posix(): f.read_bytes() for f in entries}
    data[MANIFEST] = host_checklist(data, app, version, rid)
    return data


def collect(app, version, publish_root=PUBLISH):
    folder = publish_root / app / ("release_win-x64" if app == APPS[0] else "release")
    require(folder.is_dir(), "publish " + app + " to " + str(folder) + " before packaging")
    entries = [f for f in folder.rglob("*") if f.is_file() and f.suffix.lower() not in (".xml", ".pdb")]
    data = {f.relative_to(folder).as_posix(): f.read_bytes() for f in entries}
    data[MANIFEST] = (host_checklist(data, app, version, "win-x64")
                      if "Ate.Runner.Core.dll" in data or "Ate.Remote.dll" in data else checklist(data, app, version))
    return data


def pack(app, data, output):
    manifest = json.loads(data[MANIFEST])
    rid = manifest["rid"]
    if app == "Ate.Runner" and rid == "win-x64":
        require(manifest["bytes"] < 50 * 1024 * 1024, "Runner runtime too large")
    output.mkdir(parents=True, exist_ok=True)
    path = output / (app + "-" + rid + ".zip")
    with tempfile.TemporaryDirectory(dir=output) as staging:
        temp = Path(staging) / path.name
        with zipfile.ZipFile(temp, "w") as archive:
            for name in sorted(data):
                info = zipfile.ZipInfo(name)
                if name == app and rid.startswith("linux-"):
                    info.create_system = 3
                    info.external_attr = 0o100755 << 16
                archive.writestr(info, data[name], zipfile.ZIP_DEFLATED, 6)
        _, meta = read_archive(temp)
        os.replace(temp, path)
    print(app, meta["version"], len(meta["files"]), meta["bytes"], path.stat().st_size, digest(path.read_bytes()))


def read_extensions(folder):
    """Only accept explicitly selected registration/image pairs from the trusted build output."""
    if folder is None:
        return {}
    entries = list(folder.iterdir())
    require(0 < len(entries) <= 32, "select one to sixteen registered extensions")
    data = {}
    for entry in entries:
        require(re.fullmatch(r"[0-9A-F]{64}\.(ateext|dll)", entry.name) and entry.is_file()
                and entry.resolve().parent == folder.resolve(), "unexpected extension file")
        maximum = 16_000_000 if entry.suffix == ".dll" else 2_000_000
        require(0 < entry.stat().st_size <= maximum, "extension size")
        data[entry.name] = entry.read_bytes()
    check_extensions(data)
    return data


def check_extensions(data):
    require(len(data) <= 32 and sum(map(len, data.values())) <= 64_000_000, "extension set too large")
    for name, body in data.items():
        require(re.fullmatch(r"[0-9A-F]{64}\.(ateext|dll)", name) and
                0 < len(body) <= (16_000_000 if name.endswith(".dll") else 2_000_000), "invalid extension entry")
    registrations = {}
    for stem in {Path(name).stem for name in data}:
        require(stem + ".dll" in data and stem + ".ateext" in data, "missing runtime registration or image")
        image = data[stem + ".dll"]
        registration = unique_json(data[stem + ".ateext"])
        pin = registration["Module"]
        contract = registration["Contract"]
        require(registration["Format"] == "ATE.NET/Extension/1" and
                pin["Digest"] == stem == digest(image).upper() and
                pin["Id"] == contract["Id"] and len(pin["Id"]) <= 80 and
                re.fullmatch(r"[a-zA-Z0-9_-]+(?:\.[a-zA-Z0-9_-]+)*", pin["Id"]) and
                type(pin["Version"]) is int and 0 < pin["Version"] == contract["Version"] and
                isinstance(contract["Algorithms"], list) and 0 < len(contract["Algorithms"]) <= 128,
                "registration or image mismatch")
        registrations[stem] = registration
    return registrations


def unique_json(data):
    def pairs(items):
        result = dict(items)
        require(len(result) == len(items), "duplicate component manifest field")
        return result
    return json.loads(data, object_pairs_hook=pairs)


def component_entry(path, maximum):
    require(not path.is_symlink() and path.is_file() and path.resolve().parent == path.parent.resolve(),
            "unexpected component file")
    require(0 < path.stat().st_size <= maximum, "component file size")
    with path.open("rb") as stream:
        data = stream.read(maximum + 1)
    require(0 < len(data) <= maximum, "component file size")
    return data


def component_directory(path):
    require(not path.is_symlink() and path.is_dir() and path.resolve() == path.parent.resolve() / path.name,
            "unexpected component directory")


DOMAIN = "ATE.NET/Domain/1"
DOMAIN_RECORD = "ATE.NET/InstalledDomains/1"
DOMAIN_LIBRARY = "Runtime/library.atelib"
DOMAIN_EXT = "Runtime/extensions/"
DOMAIN_VIEWER = "Desktop/Viewer.dll"
DOMAIN_DESIGNER = "Desktop/Designer.dll"
LIBRARY_LIMIT = 2_000_512
DESKTOP_LIMIT = 16_000_000


def domain_library(raw):
    """Check the exact exported .atelib envelope without re-encoding .NET numbers or strings."""
    envelope = unique_json(raw)
    locked = envelope["Library"]
    pin, content = locked["Pin"], locked["Content"]
    prefix = b'{"Format":"ATE.NET/Library/1","Library":{"Pin":' + json.dumps(
        pin, separators=(",", ":")).encode() + b',"Content":'
    require(0 < len(raw) <= LIBRARY_LIMIT and raw.startswith(prefix) and raw.endswith(b"}}}") and
            set(pin) == {"Id", "Version", "Digest"} and pin["Id"] == content["Id"] and
            len(pin["Id"]) <= 80 and re.fullmatch(r"[a-zA-Z0-9_-]+(?:\.[a-zA-Z0-9_-]+)*", pin["Id"]) and
            type(pin["Version"]) is int and 0 < pin["Version"] == content["Version"] and
            digest(raw[len(prefix):-2]).upper() == pin["Digest"] and
            content["Schema"] == content["Engine"] == content["Controls"] == 1 and
            isinstance(content["Nodes"], list) and len(content["Nodes"]) <= 128 and
            ("Methods" not in content or isinstance(content["Methods"], list) and
             0 < len(content["Methods"]) <= 64 and
             all(isinstance(m, dict) and m.get("Id") and "Library" not in m for m in content["Methods"])) and
            (content["Nodes"] or content.get("Methods")) and len(content["Dependencies"]) <= 16,
            "invalid exported component library or content digest")
    return pin, content


def domain_manifest(data):
    pin, library = domain_library(data[DOMAIN_LIBRARY])
    extensions = {name[len(DOMAIN_EXT):]: raw for name, raw in data.items() if name.startswith(DOMAIN_EXT)}
    registrations = check_extensions(extensions)
    required = set()
    for node in library["Nodes"]:
        call = node.get("Managed")
        if call is None:
            continue
        module = call["Module"]
        stem = module["Digest"]
        require(stem in registrations, "missing runtime registration for " + module["Id"])
        descriptor = registrations[stem]
        require(descriptor["Module"] == module and
                sum(a["Key"] == call["Algorithm"] and a["Version"] == call["Version"]
                    for a in descriptor["Contract"]["Algorithms"]) == 1, "missing or ambiguous domain algorithm")
        required.update({stem + ".dll", stem + ".ateext"})
    require(set(extensions) == required, "domain contains unused or missing runtime extensions")
    for name in data:
        require(name in (DOMAIN_LIBRARY, DOMAIN_VIEWER, DOMAIN_DESIGNER) or name.startswith(DOMAIN_EXT),
                "unexpected domain file")
    if DOMAIN_VIEWER in data and DOMAIN_DESIGNER in data:
        require(data[DOMAIN_VIEWER] != data[DOMAIN_DESIGNER], "viewer and designer must be separate assemblies")
    for name in (DOMAIN_VIEWER, DOMAIN_DESIGNER):
        if name in data:
            require(0 < len(data[name]) <= DESKTOP_LIMIT and data[name].startswith(b"MZ"), "invalid desktop image")
    return {"Format": DOMAIN, "Library": pin, "Files": {k: digest(v).upper() for k, v in data.items()}}


def read_domain(path):
    with zipfile.ZipFile(path) as archive:
        entries = archive.infolist()
        require(len(entries) <= 36 and len(entries) == len(set(archive.namelist())) and
                sum(item.file_size for item in entries) <= 100_000_000, "oversize or duplicate domain entries")
        data = {}
        for item in entries:
            limit = {"manifest.json": 65536, DOMAIN_LIBRARY: LIBRARY_LIMIT,
                     DOMAIN_VIEWER: DESKTOP_LIMIT, DOMAIN_DESIGNER: DESKTOP_LIMIT}.get(item.filename)
            if limit is None:
                require(item.filename.startswith(DOMAIN_EXT) and
                        re.fullmatch(r"[0-9A-F]{64}\.(dll|ateext)", item.filename[len(DOMAIN_EXT):]),
                        "unexpected domain entry")
                limit = 16_000_000 if item.filename.endswith(".dll") else 2_000_000
            require(0 < item.file_size <= limit and not item.flag_bits & 1 and
                    item.compress_type in (zipfile.ZIP_DEFLATED, zipfile.ZIP_STORED), "invalid domain entry")
            data[item.filename] = archive.read(item)
    raw = data.pop("manifest.json")
    require(raw == encode(domain_manifest(data)), "domain manifest or file digest mismatch")
    return data


def pack_domain(library, output, registry=None, viewer=None, designer=None):
    data = {DOMAIN_LIBRARY: component_entry(library, LIBRARY_LIMIT)}
    data.update({DOMAIN_EXT + name: raw for name, raw in read_extensions(registry).items()})
    for key, source in ((DOMAIN_VIEWER, viewer), (DOMAIN_DESIGNER, designer)):
        if source:
            data[key] = component_entry(source, DESKTOP_LIMIT)
    write_domain(output, data)


def domain_for_host(path, app):
    # Share the same selection when preparing an offline delivery and when installing the full bundle.
    data = read_domain(path)
    if app != "Ate.Studio":
        data.pop(DOMAIN_DESIGNER, None)
    if app == HEADLESS:
        data.pop(DOMAIN_VIEWER, None)
    return data


def write_domain(output, data):
    data = {**data, "manifest.json": encode(domain_manifest(data))}
    require(output.suffix.lower() == ".atedomain", "use an .atedomain output")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as folder:
        stage = Path(folder) / "domain.zip"
        with zipfile.ZipFile(stage, "w") as archive:
            for name in sorted(data):
                archive.writestr(zipfile.ZipInfo(name), data[name], zipfile.ZIP_DEFLATED, 6)
        read_domain(stage)
        os.replace(stage, output)


def select_domains(app, paths, extensions):
    """Build a role-specific installation. Only the selected files enter its identity."""
    if not paths:
        return {}
    require(len(paths) <= 32, "at most 32 domains per host")
    installed, libraries, records, implementations = {}, {}, {}, {}
    total = 0
    for path in paths:
        data = domain_for_host(path, app)
        raw = data[DOMAIN_LIBRARY]
        pin, content = domain_library(raw)
        key = pin["Id"]
        require(key not in libraries, "duplicate installed domain: " + key)
        libraries[key] = (pin, content["Dependencies"])
        for name, body in data.items():
            if name.startswith(DOMAIN_EXT):
                require(extensions.setdefault(name[len(DOMAIN_EXT):], body) == body, "conflicting algorithm registration")
        require(len(extensions) <= 32 and sum(map(len, extensions.values())) <= 64_000_000, "extension set too large")

        def keep(name, suffix):
            nonlocal total
            if name not in data:
                return None
            identity = digest(data[name]).upper()
            filename = identity + suffix
            if filename not in installed:
                total += len(data[name])
                require(total <= 128_000_000, "selected domains too large")
                installed[filename] = data[name]
            return identity

        records[key] = {"Pin": pin, "Library": keep(DOMAIN_LIBRARY, ".atelib"),
                        "Viewer": keep(DOMAIN_VIEWER, ".dll"), "Designer": keep(DOMAIN_DESIGNER, ".dll")}

    # Include legacy registrations as well as domain algorithms when checking for conflicting images.
    for name, body in extensions.items():
        if name.endswith(".ateext"):
            module = unique_json(body)["Module"]
            identity = (module["Id"], module["Version"])
            require(implementations.setdefault(identity, module["Digest"]) == module["Digest"],
                    "same runtime ID and version refer to different images")

    heights = {}

    def visit(key, stack):
        require(key not in stack, "cyclic domain reference")
        if key in heights:
            return heights[key]
        height = 1
        for dep in libraries[key][1]:
            name = dep["Id"]
            require(name in libraries and libraries[name][0] == dep, "missing or mismatched domain dependency: " + name)
            height = max(height, 1 + visit(name, stack | {key}))
        require(height <= 8, "domain dependency depth exceeds eight")
        heights[key] = height
        return height

    for key in libraries:
        visit(key, set())
    installed["installed.json"] = encode({"Format": DOMAIN_RECORD, "Host": app,
                                           "Libraries": [records[key] for key in sorted(records)]})
    return installed


def installed_domains(folder):
    if not (folder.exists() or folder.is_symlink()):
        return {}
    component_directory(folder)
    data = {}
    total = 0
    for path in folder.iterdir():
        require(len(data) < 97 and (path.name == "installed.json" or re.fullmatch(r"[0-9A-F]{64}\.(atelib|dll)", path.name)),
                "unexpected installed domain file")
        body = component_entry(path, 65536 if path.name == "installed.json" else DESKTOP_LIMIT)
        total += len(body)
        require(total <= 128_000_000 + 65536, "installed domains too large")
        require(path.name == "installed.json" or digest(body).upper() == path.stem, "installed domain digest mismatch")
        data[path.name] = body
    require("installed.json" in data, "missing installed domain index")
    return data


def read_gui_component(folder, app, host_data):
    if folder is None:
        return {}
    component_directory(folder)
    editor = app == "Ate.Studio"
    files = GUI_FILES | ({"Ate.GuiAutomation.Studio.dll"} if editor else set())
    require({path.name for path in folder.iterdir()} == files | {GUI_MANIFEST}, "unexpected component file set")
    data = {GUI_MANIFEST: component_entry(folder / GUI_MANIFEST, 64 * 1024)}
    metadata = unique_json(data[GUI_MANIFEST])
    require(set(metadata) == {"Format", "Version", "Contract", "Role", "Files", "Shared"} and
            metadata["Format"] == "ATE.NET/GuiComponent/1" and type(metadata["Contract"]) is int and
            metadata["Contract"] == 1 and metadata["Role"] == ("editor" if editor else "runtime") and
            re.fullmatch(r"[0-9]+(?:\.[0-9]+){1,3}", metadata["Version"]), "component manifest or role")
    shared = {"Ate.Engine", "SimpleSharp.TestEngine"} | ({"Ate.Controls"} if editor else set())
    require(metadata["Shared"] == {name: digest(host_data[name + ".dll"]).upper() for name in shared},
            "component shared assembly mismatch")
    require(set(metadata["Files"]) == files, "unexpected component manifest file set")
    for name in sorted(files):
        image = component_entry(folder / name, 32 * 1024 * 1024)
        pin = metadata["Files"][name]
        require(type(pin["Length"]) is int and pin == {"Length": len(image), "Digest": digest(image).upper()},
                "component file mismatch")
        data[name] = image
    return data


def gui_install_record(app, component):
    return encode({"Host": app, "ManifestDigest": digest(component[GUI_MANIFEST]).upper()})


def publish_directory(stage, destination):
    # A Windows reader can temporarily prevent renaming a directory of newly written binaries.
    # Retry just the same atomic rename, never the install or the switch to the active version.
    for attempt in range(7):
        try:
            stage.rename(destination)
            return
        except PermissionError as error:
            if (attempt == 6 or getattr(error, "winerror", None) not in (5, 32, 33)
                    or destination.exists() or not stage.is_dir()):
                raise
            time.sleep(0.01 * 2**attempt)


def stage_gui_component(app, version, host, runtime, editor, license_file, destination):
    require(re.fullmatch(r"[0-9]+(?:\.[0-9]+){1,3}", version), "invalid component version")
    require((app == "Ate.Studio") == (editor is not None), "Studio requires the editor assembly")
    require(not destination.exists(), "select a new component staging directory")
    data = {name: component_entry(runtime / name, 32 * 1024 * 1024) for name in GUI_FILES - {"LICENSE.txt"}}
    data["LICENSE.txt"] = component_entry(license_file, 32 * 1024 * 1024)
    shared = {"Ate.Engine", "SimpleSharp.TestEngine"}
    if editor is not None:
        data["Ate.GuiAutomation.Studio.dll"] = component_entry(editor / "Ate.GuiAutomation.Studio.dll", 32 * 1024 * 1024)
        shared.add("Ate.Controls")
    metadata = {"Format": "ATE.NET/GuiComponent/1", "Version": version, "Contract": 1,
                "Role": "editor" if editor is not None else "runtime",
                "Files": {name: {"Length": len(image), "Digest": digest(image).upper()} for name, image in data.items()},
                "Shared": {name: digest(component_entry(host / (name + ".dll"), 32 * 1024 * 1024)).upper()
                           for name in shared}}
    data[GUI_MANIFEST] = encode(metadata)
    destination.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(dir=destination.parent))
    try:
        for name, image in data.items():
            (stage / name).write_bytes(image)
        publish_directory(stage, destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)


def read_panel(folder, meta, component, *, published=False):
    if folder is None:
        return {}
    require(component and meta["rid"] == "win-x64" and meta["format"] == PORTABLE,
            "the DC panel requires an installed Windows x64 host with GUI automation")
    component_directory(folder)
    native = NATIVE_NO_ICU if (folder / "zlib1.dll").exists() else NATIVE
    names = {path.name for path in folder.iterdir()
             if not (published and path.suffix in (".pdb", ".xml") and path.stem in PANEL_MANAGED)}
    require(len(names) <= 64, "too many panel files")
    allowed = {name + ".dll" for name in PANEL_MANAGED | native} | {"SimpleSharp.Gui.Pinyin-LICENSE.txt",
              PANEL + ".exe", PANEL + ".deps.json", PANEL + ".runtimeconfig.json"}
    require(names == allowed, "unexpected panel files: " + ", ".join(sorted(names ^ allowed)))
    files = {name: component_entry(folder / name, MAX) for name in sorted(names)}
    runtime_checklist(files, PANEL, "1", "win-x64", PANEL_MANAGED, {name + ".dll" for name in native},
                      {"SimpleSharp.Gui.Pinyin-LICENSE.txt"}, set())
    protocol = "SimpleSharp.Gui.Automation.Protocol.dll"
    require(files[protocol] == component[protocol], "panel and GUI component protocol mismatch")
    return files


def panel_record(app, component, panel):
    return encode({"Format": "ATE.NET/DcPanel/1", "Host": app, "GuiDigest": digest(component[GUI_MANIFEST]).upper(),
                   "Files": {name: {"Length": len(image), "Digest": digest(image).upper()} for name, image in panel.items()}})


def installation_id(data, extensions, component=None, panel=None, domains=None):
    if domains:
        require(json.loads(data[MANIFEST])["format"] == PORTABLE, "domains require a portable host release")
        return digest(encode({"base": installation_id(data, extensions, component, panel),
                              "domains": {name: digest(b) for name, b in domains.items()}}))
    if component:
        require(json.loads(data[MANIFEST])["format"] in (CURRENT, PORTABLE), "unsupported host release format")
        identity = {"application": digest(data[MANIFEST]),
                    "extensions": {name: digest(b) for name, b in extensions.items()},
                    "gui-automation": {name: digest(b) for name, b in component.items()}}
        if panel:
            identity["dc-panel"] = {name: digest(b) for name, b in panel.items()}
        return digest(encode(identity))
    if not extensions:
        return digest(data[MANIFEST])
    require(json.loads(data[MANIFEST])["format"] in (CURRENT, PORTABLE), "older releases cannot load extensions")
    return digest(encode({"application": digest(data[MANIFEST]),
                          "extensions": {name: digest(b) for name, b in extensions.items()}}))


def validated(home, ref):
    require(isinstance(ref, str) and re.fullmatch("[0-9a-f]{64}", ref), "invalid release reference")
    folder = home / "versions" / ref
    require(folder.resolve().is_relative_to(home.resolve()), "unexpected install location")
    component_root = folder / "components"
    install_record = folder / GUI_INSTALL
    has_component = component_root.exists() or component_root.is_symlink() or install_record.exists() or install_record.is_symlink()
    excluded = {"extensions", "components", GUI_INSTALL} if has_component else {"extensions"}
    domains = installed_domains(folder / "domains")
    if domains:
        excluded.add("domains")
    has_panel = any(p.exists() or p.is_symlink() for p in [folder / PANEL_INSTALL, folder / "dc-panel"])
    if has_panel:
        excluded.update({"dc-panel", PANEL_INSTALL})
    data = {p.name: p.read_bytes() for p in folder.iterdir() if p.name not in excluded}
    meta = verify(data)
    component = {}
    if has_component:
        component_directory(component_root)
        require({path.name for path in component_root.iterdir()} == {"gui-automation"}, "unexpected component directory set")
        component = read_gui_component(component_root / "gui-automation", meta["app"], data)
        require(component_entry(install_record, 64 * 1024) == gui_install_record(meta["app"], component),
                "component installation record mismatch")
    registry = folder / "extensions"
    require(registry.resolve().parent == folder.resolve(), "unexpected extension directory")
    extensions = read_extensions(registry if registry.exists() else None)
    panel = read_panel(folder / "dc-panel" if has_panel else None, meta, component)
    if panel:
        require(component_entry(folder / PANEL_INSTALL, 64 * 1024) == panel_record(meta["app"], component, panel),
                "panel installation record mismatch")
    require(installation_id(data, extensions, component, panel, domains) == ref, "installation changed")
    exe = folder / entrypoint(meta["app"], meta["rid"])
    if meta["rid"].startswith("linux-"):
        require(exe.stat().st_mode & 0o111, "missing executable bit")
    return exe


def switch(home, current, previous):
    path = validated(home, current)
    with tempfile.NamedTemporaryFile(dir=home, delete=False) as stream:
        stream.write(encode({"current": current, "previous": previous}))
    try:
        os.replace(stream.name, home / "active.json")
    finally:
        Path(stream.name).unlink(missing_ok=True)
    return path


def install(home, archive, registry=None, gui=None, enable_panel_simulator=None, domains=None):
    data, meta = read_archive(archive)
    extensions = read_extensions(registry)
    component = read_gui_component(gui, meta["app"], data)
    panel = read_panel(enable_panel_simulator, meta, component, published=True)
    selected = select_domains(meta["app"], domains, extensions)
    ref = installation_id(data, extensions, component, panel, selected)
    state = home / "active.json"
    current = None
    if state.exists():
        current = json.loads(state.read_bytes())["current"]
        path = validated(home, current)
        old = json.loads((path.parent / MANIFEST).read_bytes())
        require(old["app"] == meta["app"] and old["rid"] == meta["rid"],
                "use a separate install directory per application and platform")
        if current == ref:
            return path
    else:
        require(not home.exists() or not any(home.iterdir()), "select an empty installation directory")
    versions = home / "versions"
    versions.mkdir(parents=True, exist_ok=True)
    require(versions.resolve().is_relative_to(home.resolve()), "unexpected version directory")
    if not (versions / ref).exists():
        stage = Path(tempfile.mkdtemp(dir=versions))
        try:
            for name, content in data.items():
                (stage / name).write_bytes(content)
                if name == meta["app"] and meta["rid"].startswith("linux-"):
                    (stage / name).chmod(0o755)
            if selected:
                (stage / "domains").mkdir()
                for name, content in selected.items():
                    (stage / "domains" / name).write_bytes(content)
            if extensions:
                (stage / "extensions").mkdir()
                for name, content in extensions.items():
                    (stage / "extensions" / name).write_bytes(content)
            if component:
                location = stage / "components" / "gui-automation"
                location.mkdir(parents=True)
                for name, content in component.items():
                    (location / name).write_bytes(content)
                (stage / GUI_INSTALL).write_bytes(gui_install_record(meta["app"], component))
            if panel:
                (stage / "dc-panel").mkdir()
                for name, content in panel.items():
                    (stage / "dc-panel" / name).write_bytes(content)
                (stage / PANEL_INSTALL).write_bytes(panel_record(meta["app"], component, panel))
            publish_directory(stage, versions / ref)
        finally:
            if stage.exists():
                shutil.rmtree(stage)
    return switch(home, ref, current)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    p = commands.add_parser("pack")
    p.add_argument("--version", required=True)
    p.add_argument("--app", choices=HOSTS, help="package one standalone application")
    p.add_argument("--rid", choices=RIDS, help="target operating system and architecture for --app")
    p.add_argument("--check-revision", action="store_true",
                   help="verify a Git revision (optionally suffixed -local) against the Windows builds and SimpleSharp")
    p.add_argument("--publish-root", type=Path, default=PUBLISH,
                   help="read existing dotnet publish outputs under this directory")
    p.add_argument("--output", type=Path, default=PUBLISH)
    p = commands.add_parser("pack-domain", help="build a portable, role-selectable domain package")
    p.add_argument("library", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--extensions", type=Path, help="exact runtime registrations referenced by this library")
    p.add_argument("--viewer", type=Path, help="optional result viewer assembly")
    p.add_argument("--designer", type=Path, help="optional Studio parameter editor assembly")
    p = commands.add_parser("export-domain", help="prepare an existing domain for an offline host")
    p.add_argument("archive", type=Path)
    p.add_argument("output", type=Path)
    p.add_argument("--app", choices=HOSTS, required=True)
    p = commands.add_parser("install")
    p.add_argument("--domain", action="append", type=Path, help="trusted .atedomain package, repeat for dependencies")
    p.add_argument("archive", type=Path)
    p.add_argument("home", type=Path)
    p.add_argument("--extensions", type=Path, help="explicit trusted directory of precompiled .ateext/.dll pairs")
    p.add_argument("--gui-automation", type=Path, help="explicit trusted directory of GUI automation component files")
    p.add_argument("--enable-panel-simulator", type=Path, help="opt in to the trusted Windows DC simulator publish directory")
    p = commands.add_parser("stage-gui")
    p.add_argument("--app", choices=HOSTS, required=True)
    p.add_argument("--version", required=True)
    p.add_argument("--host", type=Path, required=True, help="matching host publish directory")
    p.add_argument("--runtime", type=Path, required=True, help="compiled GUI runtime directory")
    p.add_argument("--editor", type=Path, help="compiled GUI editor directory for Studio")
    p.add_argument("--license", type=Path, required=True, help="distribution license file")
    p.add_argument("--output", type=Path, required=True)
    for op in ("rollback", "locate"):
        commands.add_parser(op).add_argument("home", type=Path)
    args = parser.parse_args()
    if args.command == "pack":
        if args.app or args.rid:
            require(args.app and args.rid, "specify both --app and --rid")
            data = collect_host(args.app, args.version, args.rid, args.publish_root)
            if args.check_revision:
                verify_revision(data, args.version)
            pack(args.app, data, args.output)
            return
        builds = {app: collect(app, args.version, args.publish_root) for app in APPS}
        studio, runner = (builds[app] for app in APPS)
        require(all(studio.get(key) == data for key, data in runner.items() if key != MANIFEST and
                    not key.startswith("Ate.Runner.")), "Studio and Runner shared files differ")
        if args.check_revision:
            revisions = {verify_revision(data, args.version) for data in builds.values()}
            require(len(revisions) == 1, "Studio and Runner build revisions do not match")
        for app, data in builds.items():
            pack(app, data, args.output)
    elif args.command == "pack-domain":
        pack_domain(args.library, args.output, args.extensions, args.viewer, args.designer)
        print(args.output)
    elif args.command == "export-domain":
        require(args.archive.resolve() != args.output.resolve(), "select a separate domain output")
        write_domain(args.output, domain_for_host(args.archive, args.app))
        print(args.output)
    elif args.command == "install":
        print(install(args.home.resolve(), args.archive, args.extensions, args.gui_automation,
                      args.enable_panel_simulator, args.domain))
    elif args.command == "stage-gui":
        stage_gui_component(args.app, args.version, args.host, args.runtime, args.editor, args.license, args.output)
    else:
        home = args.home.resolve()
        state = json.loads((home / "active.json").read_bytes())
        if args.command == "locate":
            print(validated(home, state["current"]))
        else:
            require(state["previous"], "no earlier version")
            print(switch(home, state["previous"], state["current"]))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError, AttributeError, RecursionError, zipfile.BadZipFile) as exc:
        print("Deployment failed:", exc, file=sys.stderr)
        sys.exit(2)
