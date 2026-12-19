"""Check installed Visual/4 DC panel simulation on a local interactive Windows x64 desktop."""
import argparse
import base64
import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile


HERE = Path(__file__).resolve().parents[1]
ROOT = HERE.parent
deploy = runpy.run_path(str(HERE / "deploy.py"))
PUBLISH = deploy["PUBLISH"]


def rejects(action):
    try:
        action()
    except (ValueError, OSError):
        return
    raise AssertionError("invalid deployment accepted")


def check(root, checks):
    env = {k: v for k, v in os.environ.items() if k != "SIMPLESHARP_NATIVE_DIR"}
    env["ATE_DEVICE_EXTENSION_ROOT"] = str(root / "devices")

    def run(exe, *args, expected=0, cwd=None):
        proc = subprocess.run([exe, *args], cwd=cwd or exe.parent, env=env, timeout=100,
                              capture_output=True, encoding="utf-8", errors="replace")
        if proc.returncode != expected:
            if args[0] == "--run":
                for path in Path(args[2]).glob("*/reports/*/result.json"):
                    result = json.loads(path.read_bytes())["Result"]
                    print(result["State"], result["Verdict"], result["EvidenceComplete"],
                          [(s["Invocation"]["StepPath"], s["State"], s["Diagnostics"]) for s in result["Steps"]
                           if s["State"] != "Completed" or s["Diagnostics"]],
                          [(c["Kind"], c["ErrorCode"]) for c in result["Callbacks"] or []])
            raise AssertionError(f"{exe.name} {args[0]} returned {proc.returncode}: {proc.stderr} {proc.stdout}")
        return proc.stdout

    # Never use the contents of the data/package directory to locate or enable the panel.
    hosts = {}
    panel = PUBLISH / "Ate.PanelSimulator" / "release_win-x64"
    assembly = PUBLISH.parent / "bin" / "Ate.GuiAutomation.Studio" / "release"
    notice = root / "test-license.txt"
    notice.write_text("Local simulation check only. Not for distribution.", encoding="utf-8")
    for app in deploy["HOSTS"]:
        studio = app == "Ate.Studio"
        build = PUBLISH / app / ("release" if app == "Ate.Runner" else "release_win-x64")
        data = (deploy["collect_host"](app, "check", "win-x64") if app == deploy["HEADLESS"]
                else deploy["collect"](app, "check"))
        assert not any("Automation" in name or "PanelSimulator" in name for name in data)
        deploy["pack"](app, data, root)
        archive = root / (app + "-win-x64.zip")
        gui = root / ("component-" + app)
        deploy["stage_gui_component"](app, "1.0", build, assembly, assembly if studio else None, notice, gui)
        home = root / app
        install = deploy["install"]
        rejects(lambda: install(home, archive, enable_panel_simulator=panel))
        plain = install(home, archive)
        component_only = install(home, archive, gui=gui)
        enabled = install(home, archive, gui=gui, enable_panel_simulator=panel)
        assert len({plain, component_only, enabled}) == 3
        assert deploy["validated"](home, enabled.parent.name) == enabled
        hosts[app] = (plain, component_only, enabled)

    plain_studio, editor, studio = hosts["Ate.Studio"]
    source = root / "DcPanel.atevis"
    run(plain_studio, "--create-panel-example", source)
    run(plain_studio, "--publish-visual", source, root / "packages")
    package, = (root / "packages").glob("*.atepkg")
    plan = json.loads(source.read_bytes())
    assert plan["Schema"] == 4 and json.loads(package.read_bytes())["MinimumRunner"] == 4
    spec, = [s for s in plan["Specs"] if s["Name"] == "电压显示误差"]
    spec.update(Low=-.02, High=.02)
    source.write_text(json.dumps(plan), encoding="utf-8")
    run(studio, "--publish-visual", source, root / "narrow")
    narrow, = (root / "narrow").glob("*.atepkg")
    source.unlink()
    run(plain_studio, "--inspect-panel", "Read", expected=2)
    run(editor, "--inspect-panel", "Read", expected=2)
    assert {c["Id"] for c in json.loads(run(studio, "--inspect-panel", "Read"))} == {"voltage", "current"}
    run(studio, "--inspect-panel", "external", expected=2)
    print("Offline authoring, installed Studio editor and operation-filtered live choices passed.")

    if checks:
        for case in ["--panel-project", "--panel-target", "--panel-pick", "--panel-system"]:
            args = [] if case == "--panel-project" else [studio.parent]
            print(run(checks, case, *args, cwd=ROOT).strip())

    for app in ("Ate.Runner", "Ate.Runner.Headless"):
        plain, runtime, exe = hosts[app]
        denied = root / ("denied-" + app)
        for disabled in (plain, runtime):
            run(disabled, "--run", package, denied, "SIM-A", expected=2)
        run(exe, "--run", package, denied, "SIM-A", "SIM-B", expected=2)
        image = exe.parent / "dc-panel" / "Ate.PanelSimulator.dll"
        original = image.read_bytes()
        try:
            image.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
            rejects(lambda: deploy["validated"](root / app, exe.parent.name))
            run(exe, "--run", package, denied, "SIM-A", expected=2)
        finally:
            image.write_bytes(original)
        assert not list(denied.glob("*/source.atevis"))
        assert deploy["validated"](root / app, exe.parent.name) == exe
        for pkg, verdict, code in [(package, "Pass", 0), (narrow, "Fail", 1)]:
            storage = root / (app + "-" + verdict)
            run(exe, "--run", pkg, storage, "SIM-A", expected=code)
            report, = storage.glob("*/reports/A/result.json")
            body = json.loads(report.read_bytes())
            result = body["Result"]
            assert result["State"] == "Completed" and result["Verdict"] == verdict and result["EvidenceComplete"]
            assert result["Simulation"] and result["StationId"] == "A"
            assert result["Inputs"]["packageId"]["value"] == deploy["digest"](pkg.read_bytes()).upper()
            assert len(result["Callbacks"]) == 3 and all(c["Safety"] == "SafeRetired" for c in result["Callbacks"])
            assert {op["Role"] for op in result["Operations"]} == {"supply", "load", "meter"}
            steps = {s["Outputs"]["node"]["value"]: s for s in result["Steps"] if "node" in s["Outputs"]}
            assert abs(steps["compare"]["Outputs"]["value"]["value"] - .037) < 1e-10
            assert steps["compareI"]["Outputs"]["value"]["value"] == 0
            shot, = [a for a in body["Manifest"]["Artifacts"] if a["Descriptor"]["Kind"] == "Screenshot"]
            assert shot["Descriptor"]["Required"] and shot["Descriptor"]["StationRunId"] == result["StationRunId"]
            assert shot["Descriptor"]["Invocation"] == steps["snapshot"]["Invocation"]
            assert shot["ArtifactId"] == steps["snapshot"]["Outputs"]["screenshot"]["value"]
            png = report.parents[2] / "data" / "content" / (shot["ArtifactId"].replace("-", "") + ".bin")
            assert shot["Sha256"] == deploy["digest"](png.read_bytes()).upper()
            assert base64.b64encode(png.read_bytes()) in report.with_name("summary.html").read_bytes()
            assert report.with_name("report.html").stat().st_size > 0
            print(app, verdict, "verified package, active controls, meter, safety, image and report.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checks", type=Path, help="also run the compiled Ate.Checks executable against the same installation")
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("requires an interactive Windows desktop")
    out = ROOT / "build" / "validation"
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out) as root:
        check(Path(root), args.checks.resolve() if args.checks else None)


if __name__ == "__main__":
    main()
