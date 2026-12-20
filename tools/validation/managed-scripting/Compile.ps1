# Run in a PowerShell 7 process that ships Roslyn. No project or user DLL is loaded here.
using namespace Microsoft.CodeAnalysis
using namespace Microsoft.CodeAnalysis.CSharp
using namespace Microsoft.CodeAnalysis.Emit

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][string] $ApplicationDirectory,
    [Parameter(Mandatory)][string] $ReferenceDirectory,
    [switch] $CheckExamples
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path (Join-Path $PSScriptRoot '../../../examples/managed-scripting')).Path
$framework = @(Get-ChildItem -LiteralPath $ReferenceDirectory -Filter '*.dll' -File | Sort-Object Name)
if (!$framework.Count) { throw 'Missing .NET 10 reference pack' }
$library = [OutputKind]::DynamicallyLinkedLibrary
$console = [OutputKind]::ConsoleApplication
$parse = [CSharpParseOptions]::Default.WithLanguageVersion([LanguageVersion]::CSharp12)
$emit = [EmitOptions]::new().WithDebugInformationFormat([DebugInformationFormat]::PortablePdb)
$runtimeRefs = [MetadataReference[]] @($framework | ForEach-Object { [MetadataReference]::CreateFromFile($_.FullName) })
$apiRefs = [MetadataReference[]] @($runtimeRefs | Where-Object {
    [IO.Path]::GetFileName($_.Display) -in 'System.Runtime.dll','System.Collections.dll','System.Threading.dll','System.Threading.Tasks.dll'
})
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null

function Build-ExampleAssembly {
    param([string] $Name, [OutputKind] $Kind, [string[]] $Paths, [MetadataReference[]] $References,
          [string] $Replace = '', [string] $With = '', [string] $Expect = '')
    $options = [CSharpCompilationOptions]::new($Kind).WithDeterministic($true).
        WithNullableContextOptions([NullableContextOptions]::Enable).WithGeneralDiagnosticOption([ReportDiagnostic]::Error)
    $trees = [SyntaxTree[]] @(foreach ($file in $Paths) {
        $text = [IO.File]::ReadAllText($file)
        if ($Replace) { $text = $text.Replace($Replace, $With) }
        [CSharpSyntaxTree]::ParseText($text, $parse, [IO.Path]::GetFileName($file), [Text.Encoding]::UTF8)
    })
    $compilation = [CSharpCompilation]::Create($Name, $trees, $References, $options)
    $pe = [IO.MemoryStream]::new()
    $pdb = [IO.MemoryStream]::new()
    try {
        $result = $compilation.Emit($pe, $pdb, $null, $null, $null, $emit, [Threading.CancellationToken]::None)
        $errors = @($result.Diagnostics | Where-Object Severity -eq Error)
        if ($Expect) {
            if ($result.Success -or $Expect -notin $errors.Id) { throw "Expected $Expect, got $errors" }
            Write-Host "Rejected: $($errors[0])"
            return
        }
        if (!$result.Success) { throw ($errors -join [Environment]::NewLine) }
        if ($CheckExamples -and $Name -eq 'LoadSweep') {
            # Use the receiver at the call site. Looking at words in the file would also suggest driver APIs.
            $model = $compilation.GetSemanticModel($trees[0])
            $access = $trees[0].GetRoot().DescendantNodes() | Where-Object {
                $_ -is [Syntax.MemberAccessExpressionSyntax] -and $_.Name.ToString() -ceq 'MeasureVoltageAsync'
            } | Select-Object -First 1
            $token = [Threading.CancellationToken]::None
            $type = [Microsoft.CodeAnalysis.CSharp.CSharpExtensions]::GetTypeInfo($model, $access.Expression, $token).Type
            $members = @(([INamespaceOrTypeSymbol] $type).GetMembers() | ForEach-Object { ([ISymbol] $_).Name })
            if ('MeasureVoltageAsync' -notin $members -or 'SetLoadAsync' -notin $members -or 'QueryNumberAsync' -in $members) {
                throw 'Unexpected members on the procedure receiver.'
            }
            Write-Host "Procedure members: $($members -join ', ')"
        }
        foreach ($entry in @{dll=$pe; pdb=$pdb}.GetEnumerator()) {
            $path = Join-Path $OutputDirectory "$Name.$($entry.Key)"
            $bytes = $entry.Value.ToArray()
            if ($bytes.Length -eq 0) { throw "Empty output $path" }
            [IO.File]::WriteAllBytes($path, $bytes)
        }
        Write-Host "Built $Name.dll and portable PDB"
    }
    finally { $pe.Dispose(); $pdb.Dispose() }
}

Write-Host "Roslyn $([CSharpCompilation].Assembly.GetName().Version), refs $([IO.Path]::GetFileName($ReferenceDirectory))"
Build-ExampleAssembly BenchSdk $library "$PSScriptRoot/BenchSdk.cs" $apiRefs
$sdk = [MetadataReference]::CreateFromFile((Join-Path $OutputDirectory 'BenchSdk.dll'))
$refs = [MetadataReference[]] ($apiRefs + $sdk)
$driver = Join-Path $source 'Meter.cs'
$procedure = Join-Path $source 'LoadSweep.cs'
Build-ExampleAssembly Meter $library $driver $refs
Build-ExampleAssembly LoadSweep $library $procedure $refs
if ($CheckExamples) {
    Build-ExampleAssembly Meter $library $driver $refs 'new Volts(' 'new Amperes(' 'CS0029'
    Build-ExampleAssembly LoadSweep $library $procedure $refs 'new Volts(5)' 'new Amperes(5)' 'CS1503'
    Build-ExampleAssembly LoadSweep $library $procedure $refs 'MeasureVoltageAsync' 'MeasureVoltsAsync' 'CS1061'
    Build-ExampleAssembly LoadSweep $library $procedure $refs 'await bench.SetLoadAsync' 'bench.SetLoadAsync' 'CS4014'
}

Build-ExampleAssembly ScriptWorker $console @("$PSScriptRoot/Frame.cs","$PSScriptRoot/Worker.cs") ($runtimeRefs + $sdk)
$engineRefs = @(foreach ($file in 'SimpleSharp.Core.dll','SimpleSharp.TestEngine.dll','Ate.Power.dll') {
    [MetadataReference]::CreateFromFile((Join-Path $ApplicationDirectory $file))
})
$hostSources = @("Frame.cs", "Child.cs", "Simulation.cs", "Sweep.cs", "Host.cs") | ForEach-Object { Join-Path $PSScriptRoot $_ }
Build-ExampleAssembly SimulatedHost $console $hostSources ($runtimeRefs + $engineRefs)
