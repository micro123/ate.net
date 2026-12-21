"""Verify Studio SDK exports for built-in templates and local series with Python 3.11+, Node and TypeScript 5."""
import argparse
import ast
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
FILES = {"Contract.cs", "contract.pyi", "contract.d.ts", "contract.js",
         "contract.md", "contract.json", "ate-template.json"}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def run(*args, source=None, expected=0):
    result = subprocess.run(args, input=source, text=True, encoding="utf-8", errors="replace",
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=60)
    require(result.returncode == expected, f"{args[0]} returned {result.returncode}\n{result.stdout}")
    return result.stdout


def check_family(template, extra):
    declared = {op["Method"]: op for op in extra["Operations"]}
    models = {model["Id"]: {op["Method"]: op for op in model["Operations"]} for model in extra["Models"]}
    common = {op["Method"]: op for op in extra["Common"]}
    for method, op in declared.items():
        if op["OnlyOn"] is not None:
            require(set(op["OnlyOn"]) == {m for m in models if method in models[m]}, f"{template} / {method} ownership")
    if template == "gain-box":
        def gains(commands):
            return [item["Value"] for item in commands["setGain"]["Options"]]
        require(gains(common) == [2, 4] and common["setGain"]["Initial"] is None, "Common options and initial")
        require(common["setRate"]["Maximum"] == 2000 and models["basic"]["setRate"]["Maximum"] == 10000,
                "Rate ranges")
        require(gains(models["extended"]) == [1, 2, 4, 8] and models["extended"]["setGain"]["Initial"] == 4,
                "Extended gain options")
        require(declared["diagnose"]["OnlyOn"] == ["extended"] and "diagnose" not in common, "Dedicated diagnostic")
    else:
        require(extra["MaxWaveSlot"] == 64 and common["disable"]["Required"], "Slot count and shutdown")
        for action in ("selectWave", "readWave"):
            require(declared[action]["WaveSlot"] and declared[action]["OnlyOn"] == ["extended"] and
                    action not in common, f"Wave operation {action}")


def verify(studio, tsc, folder):
    lines = run(*studio).splitlines()
    require(len(lines) == 16, "Expected 16 built-in templates")
    exports = []
    count = 0
    templates = [line.split() for line in lines]
    families = ["gain-box", "wave-generator"]
    for template, contract, version in templates + [(name, "custom." + name, "v1") for name in families]:
        series = template in families
        require(series or template.isascii() and template.isalnum(), "Unexpected template ID")
        target = folder / template
        run(*studio, ROOT / "examples/devices" / (template + ".atedevice") if series else template, target)
        require({p.name for p in target.iterdir()} == FILES, f"{template} output files")
        schema = json.loads((target / "contract.json").read_text(encoding="utf-8"))
        extra = json.loads((target / "ate-template.json").read_text(encoding="utf-8"))
        identity = {"Id": contract, "Version": int(version.removeprefix("v"))}
        require(schema["Identity"] == extra["Contract"] == identity and extra["Template"] == template,
                f"{template} contract identity")
        methods = schema["Methods"]
        if series:
            check_family(template, extra)
        else:
            require(set(extra) == {"Template", "Contract", "Operations"} and
                    all(set(m) == {"Method", "Title", "Minimum", "Maximum", "Default", "DecimalPlaces", "Fields"}
                        for m in extra["Operations"]), f"{template} legacy descriptor")
            count += len(methods)
        require({m["WireName"] for m in methods} == {m["Method"] for m in extra["Operations"]},
                f"{template} operation IDs")
        py = (target / "contract.pyi").read_text(encoding="utf-8")
        tree = ast.parse(py)
        compile(tree, "contract.pyi", "exec")
        interface, = [s for s in tree.body if isinstance(s, ast.ClassDef) and s.name == schema["InterfaceName"]]
        require([s.name for s in interface.body if isinstance(s, ast.AsyncFunctionDef)] ==
                [m["Identifier"] for m in methods], f"{template} Python aliases")
        js = target / "contract.js"
        run("node", "--input-type=module", "--check", source=js.read_text(encoding="utf-8"))
        exports.extend([target / "contract.d.ts", js])
    require(count == 33, "Expected 33 typed methods")

    # Studio must leave an existing export untouched.
    original = (folder / "meter" / "Contract.cs").read_bytes()
    run(*studio, "source", folder / "meter", expected=2)
    require((folder / "meter" / "Contract.cs").read_bytes() == original, "Existing export changed")

    # If one of these incorrect assignments becomes valid, tsc reports an unused expect-error.
    consumer = folder / "consumer.ts"
    consumer.write_text("""
import type { MeasureVoltageOutput, MeasureCurrentOutput } from "./meter/contract.js";
import type { CaptureInput, CaptureOutput } from "./scope/contract.js";
declare const current: MeasureCurrentOutput;
declare const trace: CaptureOutput;
const volts: MeasureVoltageOutput["voltage"] = trace.samples[0];
// @ts-expect-error current and voltage have different units
const wrong: MeasureVoltageOutput["voltage"] = current.current;
// @ts-expect-error the channel is a closed set
const channel: CaptureInput["channel"] = "CH3";
declare const base: CaptureInput["timebase"];
// @ts-expect-error sample count and sampling period have different units
const interval: typeof base.interval = base.count;
""", encoding="utf-8")
    run(*tsc, "--noEmit", "--strict", "--allowJs", "--checkJs", "--target", "es2022",
        "--module", "esnext", "--moduleResolution", "bundler", consumer, *exports)
    print(f"PASS {len(lines)} built-in SDKs ({count} methods), {len(families)} device families, Python stubs, JS, TypeScript units and channels")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--studio", type=Path, default=ROOT / "build/managed/bin/Ate.Studio/release/Ate.Studio.dll",
                        help="Built Studio DLL or executable")
    parser.add_argument("--tsc-js", type=Path, help="Optional path to typescript/bin/tsc for Node")
    args = parser.parse_args()
    studio = args.studio.resolve(strict=True)
    compiler = ["node", args.tsc_js.resolve(strict=True)] if args.tsc_js else [shutil.which("tsc")]
    require(compiler[0] and shutil.which("node"), "Install Node and TypeScript or pass --tsc-js")
    command = ["dotnet", studio] if studio.suffix.lower() == ".dll" else [studio]
    validation = ROOT / "build/validation"
    validation.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="device-sdk-", dir=validation) as output:
        verify([*command, "--device-sdk"], compiler, Path(output))


if __name__ == "__main__":
    main()
