# Compile the trusted examples using the Roslyn API in pwsh. The test host and script workers use .NET 10.
using namespace System.Reflection.Metadata

[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')][string] $Configuration = 'Release',
    [string] $ReferenceDirectory,
    [string] $Python = 'python3',
    [switch] $CSharpOnly
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$bin = Join-Path $repo "build/managed/bin/Ate.Checks/$($Configuration.ToLowerInvariant())"
$config = Join-Path $bin 'Ate.Checks.runtimeconfig.json'
if (!(Test-Path -LiteralPath $config)) { throw "Build tests/Ate.Checks in $Configuration first." }

$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
if (!$ReferenceDirectory) {
    $exe = Get-Item -LiteralPath $dotnet
    if ($exe.LinkType) { $exe = $exe.ResolveLinkTarget($true) }
    $pack = Join-Path $exe.DirectoryName 'packs/Microsoft.NETCore.App.Ref'
    $versions = Get-ChildItem -LiteralPath $pack -Directory | Where-Object Name -Match '^10\.\d+\.\d+$'
    $version = $versions | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$version) { throw 'Provide -ReferenceDirectory pointing to ref/net10.0 in a .NET 10 reference pack.' }
    $ReferenceDirectory = Join-Path $version.FullName 'ref/net10.0'
}
$reference = (Resolve-Path -LiteralPath $ReferenceDirectory).Path
$out = Join-Path $repo 'build/validation/typed-scripts/managed'
$compile = Join-Path $PSScriptRoot 'Compile.ps1'
$arguments = @('exec', '--runtimeconfig', $config, (Join-Path $out 'SimulatedHost.dll'), $bin)
if (!$CSharpOnly) {
    $arguments += (Get-Command $Python -CommandType Application | Select-Object -First 1).Source
    $arguments += Join-Path $repo 'examples/managed-scripting/meter.py'
}

function Get-ExampleDigests {
    foreach ($name in 'BenchSdk', 'Meter', 'LoadSweep') {
        foreach ($ext in 'dll', 'pdb') {
            (Get-FileHash -LiteralPath (Join-Path $out "$name.$ext") -Algorithm SHA256).Hash
        }
    }
}
function Test-ExampleSymbols([string] $Name, [string] $Statement) {
    $file = Join-Path $repo "examples/managed-scripting/$Name.cs"
    $target = (Select-String -LiteralPath $file -SimpleMatch $Statement | Select-Object -First 1).LineNumber
    $stream = [IO.File]::OpenRead((Join-Path $out "$Name.pdb"))
    try {
        $provider = [MetadataReaderProvider]::FromPortablePdbStream($stream)
        try {
            $reader = $provider.GetMetadataReader()
            $hits = @(foreach ($method in $reader.MethodDebugInformation) {
                $info = $reader.GetMethodDebugInformation($method)
                foreach ($point in $info.GetSequencePoints()) {
                    if ($point.IsHidden -or $point.StartLine -ne $target) { continue }
                    $document = $reader.GetDocument($point.Document)
                    if ($reader.GetString($document.Name) -ceq "$Name.cs") { $point.StartColumn }
                }
            })
            if (!$hits.Count) { throw "No source location for $Name.cs at $target" }
            Write-Host "PDB $Name.cs($target,$($hits[0]))"
        }
        finally { $provider.Dispose() }
    }
    finally { $stream.Dispose() }
}

& $compile -OutputDirectory $out -ApplicationDirectory $bin -ReferenceDirectory $reference -CheckExamples
$before = Get-ExampleDigests
& $compile -OutputDirectory $out -ApplicationDirectory $bin -ReferenceDirectory $reference 6>$null
if (($before -join ',') -cne ((Get-ExampleDigests) -join ',')) { throw 'Repeated compilation changed DLL or PDB bytes.' }
Write-Host 'Deterministic rebuild of 3 assemblies and 3 PDBs verified.'
Test-ExampleSymbols Meter 'new Volts(await'
Test-ExampleSymbols LoadSweep 'await bench.SetLoadAsync'
& $dotnet @arguments
if ($LASTEXITCODE) { throw "Simulation failed with exit code $LASTEXITCODE." }
