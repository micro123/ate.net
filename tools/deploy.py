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
import zipfile

PUBLISH = Path(__file__).resolve().parents[1] / "build/managed/publish"
MANIFEST = "ate-release.json"
APPS = ("Ate.Studio", "Ate.Runner")
NATIVE = set(("brotlicommon brotlidec bz2 freetype harfbuzz icudt78 icuuc78 libpng16 "
              "libsharpyuv libwebp libwebpdemux simple_sharp_media simple_sharp_native z").split())
BASE = set("Acornima Ate.Controls Ate.Engine Jint SimpleSharp.Core SimpleSharp.Gui SimpleSharp.Gui.Platform SimpleSharp.TestEngine".split())
EXTRA = set(("SimpleSharp.Communication SimpleSharp.Data SimpleSharp.Data.Analysis SimpleSharp.Data.Pipeline "
             "SimpleSharp.Gui.Charts SimpleSharp.Gui.Charts.Common SimpleSharp.TestEngine.Analysis "
             "SimpleSharp.TestEngine.Communication SimpleSharp.Values").split())
MAX = 64 * 1024 * 1024


def require(ok, message):
    if not ok:
        raise ValueError(message)


def files(app):
    require(app in APPS, "unknown app")
    managed = BASE | {app} | (EXTRA if app == APPS[0] else set())
    return ({name + ".dll" for name in managed | NATIVE} |
            {app + ext for ext in (".exe", ".deps.json", ".runtimeconfig.json")} |
            {"SimpleSharp.Gui.Pinyin-LICENSE.txt"})


def encode(obj):
    return (json.dumps(obj, sort_keys=True, indent=2, ensure_ascii=True) + "\n").encode()


def digest(data):
    return hashlib.sha256(data).hexdigest()


def checklist(data, app, version):
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version), "invalid release version")
    require(set(data) == files(app), "unexpected or missing runtime files")
    runtime = json.loads(data[app + ".runtimeconfig.json"])["runtimeOptions"]
    framework = runtime["framework"]
    require(runtime["tfm"] == "net10.0" and framework["name"] == "Microsoft.NETCore.App"
            and framework["version"].startswith("10."), "unexpected runtime")
    deps = sorted(json.loads(data[app + ".deps.json"])["libraries"])
    expected = BASE | {app} | (EXTRA if app == APPS[0] else set())
    require({d.split("/")[0] for d in deps} == expected and len(deps) == len(expected), "dependency mismatch")
    length = sum(map(len, data.values()))
    require(length < (50 * 1024 * 1024 if app == APPS[1] else MAX), "distribution too large")
    return encode({
        "format": "ATE.NET/Windows/1", "app": app, "version": version, "rid": "win-x64",
        "simulationOnly": True, "runtime": framework, "dependencies": deps,
        "userDirectory": "<local-app-data>/Ate.Net/" + ("Runner/" if app == APPS[1] else "") + "Simulation",
        "bytes": length, "files": {name: {"bytes": len(b), "sha256": digest(b)} for name, b in data.items()}
    })


def verify(data):
    raw = data.pop(MANIFEST)
    meta = json.loads(raw)
    require(raw == checklist(data, meta["app"], meta["version"]), "release checksum or metadata mismatch")
    data[MANIFEST] = raw
    return meta


def read_archive(path):
    with zipfile.ZipFile(path) as z:
        require(len(z.infolist()) <= 40 and sum(i.file_size for i in z.infolist()) <= MAX, "oversize archive")
        require(len(z.namelist()) == len(set(z.namelist())), "duplicate filenames")
        data = {i.filename: z.read(i) for i in z.infolist()}
    meta = verify(data)
    if meta["app"] == APPS[1]:
        require(path.stat().st_size < 25 * 1024 * 1024, "Runner archive too large")
    return data, meta


def verify_revision(data, version):
    # A Git-based package label must identify the actual Release build. Check the Windows
    # ProductVersion resource, including the SDK's source revision, before writing either ZIP.
    require(re.fullmatch("[0-9a-fA-F]{7,40}", version), "expected a Git revision as the version")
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
    require(host.startswith(version.lower()), "package revision differs from Release binaries")
    return host, next(iter(revisions["SimpleSharp."]))


def collect(app, version):
    folder = PUBLISH / app / "release"
    entries = [f for f in folder.iterdir() if f.suffix.lower() not in (".xml", ".pdb")]
    data = {f.name: f.read_bytes() for f in entries}
    data[MANIFEST] = checklist(data, app, version)
    return data


def pack(app, data, output):
    output.mkdir(parents=True, exist_ok=True)
    path = output / (app + "-win-x64.zip")
    with tempfile.TemporaryDirectory(dir=output) as staging:
        temp = Path(staging) / path.name
        with zipfile.ZipFile(temp, "w") as archive:
            for name in sorted(data):
                archive.writestr(zipfile.ZipInfo(name), data[name], zipfile.ZIP_DEFLATED, 6)
        _, meta = read_archive(temp)
        os.replace(temp, path)
    print(app, meta["version"], len(meta["files"]), meta["bytes"], path.stat().st_size, digest(path.read_bytes()))


def validated(home, ref):
    require(isinstance(ref, str) and re.fullmatch("[0-9a-f]{64}", ref), "invalid release reference")
    folder = home / "versions" / ref
    require(folder.resolve().is_relative_to(home.resolve()), "unexpected install location")
    data = {p.name: p.read_bytes() for p in folder.iterdir()}
    require(digest(data[MANIFEST]) == ref, "installation changed")
    app = verify(data)["app"]
    return folder / (app + ".exe")


def switch(home, current, previous):
    path = validated(home, current)
    with tempfile.NamedTemporaryFile(dir=home, delete=False) as stream:
        stream.write(encode({"current": current, "previous": previous}))
    try:
        os.replace(stream.name, home / "active.json")
    finally:
        Path(stream.name).unlink(missing_ok=True)
    return path


def install(home, archive):
    data, meta = read_archive(archive)
    ref = digest(data[MANIFEST])
    state = home / "active.json"
    current = None
    if state.exists():
        current = json.loads(state.read_bytes())["current"]
        path = validated(home, current)
        require(path.stem == meta["app"], "use a separate install directory per application")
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
            stage.rename(versions / ref)
        finally:
            if stage.exists():
                shutil.rmtree(stage)
    return switch(home, ref, current)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    p = commands.add_parser("pack")
    p.add_argument("--version", required=True)
    p.add_argument("--check-revision", action="store_true",
                   help="verify a Git version label against both Windows builds and their SimpleSharp revision")
    p.add_argument("--output", type=Path, default=PUBLISH)
    p = commands.add_parser("install")
    p.add_argument("archive", type=Path)
    p.add_argument("home", type=Path)
    for op in ("rollback", "locate"):
        commands.add_parser(op).add_argument("home", type=Path)
    args = parser.parse_args()
    if args.command == "pack":
        builds = {app: collect(app, args.version) for app in APPS}
        if args.check_revision:
            revisions = {verify_revision(data, args.version) for data in builds.values()}
            require(len(revisions) == 1, "Studio and Runner build revisions do not match")
        for app, data in builds.items():
            pack(app, data, args.output)
    elif args.command == "install":
        print(install(args.home.resolve(), args.archive))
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
    except (ValueError, OSError, KeyError, TypeError, zipfile.BadZipFile) as exc:
        print("Deployment failed:", exc, file=sys.stderr)
        sys.exit(2)
