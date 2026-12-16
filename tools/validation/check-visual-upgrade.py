"""Exercise the pre-M45 visual serializer with the current Debug test dependencies."""
from pathlib import Path
import os
import subprocess
import tempfile

root = Path(__file__).resolve().parents[2]
os.chdir(root)
baseline = "e780a7c799f822e94d44e298cc9556e50af99092"
checks = Path("build/managed/bin/Ate.Checks/debug").resolve()
validation = Path("build/validation")
validation.mkdir(parents=True, exist_ok=True)
with tempfile.TemporaryDirectory(prefix="visual-compat-", dir=validation) as folder:
    directory = Path(folder).resolve()
    paths = subprocess.check_output(
        ["git", "ls-tree", "-r", "--name-only", baseline, "src/Ate.Engine"], text=True)
    for source in paths.splitlines():
        if source.endswith(".cs"):
            dest = directory / source
            dest.parent.mkdir(exist_ok=True, parents=True)
            dest.write_bytes(subprocess.check_output(["git", "show", baseline + ":" + source]))
    (directory / "Baseline.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
      <ItemGroup>
        <Reference Include="SimpleSharp.TestEngine"><HintPath>$(Checks)/SimpleSharp.TestEngine.dll</HintPath></Reference>
        <Reference Include="SimpleSharp.Core"><HintPath>$(Checks)/SimpleSharp.Core.dll</HintPath></Reference>
        <Reference Include="Jint"><HintPath>$(Checks)/Jint.dll</HintPath></Reference>
        <Reference Include="Acornima"><HintPath>$(Checks)/Acornima.dll</HintPath></Reference>
      </ItemGroup>
    </Project>""")
    (directory / "Program.cs").write_text("""using Ate;
using Ate.Visual;

var sweep = VisualExamples.LoadSweep();
var meter = new Instrument("meter1", "电压表", "CH1", "MEAS:VOLT?", Port: "VOUT", Resource: "meter1");
var wired = sweep with {
    Devices = [meter], Template = ReportTemplate.Default,
    Blocks = sweep.Blocks.Select(b => b.Id == "meter" ? b with { Device = meter.Id } : b).ToArray()
};
foreach (var project in ProductModels.All.Select(ProductModels.Create).Append(wired))
{
    project.Save(Path.Combine(args[0], project.Name + ".atevis"));
    RunPackage.Publish(args[0], project);
}
""")
    out = directory / "out"
    subprocess.run(["dotnet", "build", str(directory / "Baseline.csproj"), "-v:q",
                    "--artifacts-path", str(out), "-p:Checks=" + str(checks)], check=True)
    subprocess.run(["dotnet", str(out / "bin/Baseline/debug/Baseline.dll"), str(directory)], check=True)
    subprocess.run(["dotnet", str(checks / "Ate.Checks.dll"), "--visual-upgrade", str(directory)], check=True)
