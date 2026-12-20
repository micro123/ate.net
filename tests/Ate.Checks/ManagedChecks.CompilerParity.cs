using System.Text;
using Ate.Scripts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

internal static partial class ManagedChecks
{
    // The original compiler contract, independent of SimpleSharp defaults and its cache.
    private static void CheckCompilerParity(ScriptProject source, ManagedImage image, bool instrument)
    {
        var platform = new List<MetadataReference>();
        var hashes = new StringBuilder();
        foreach (string name in ManagedImage.Framework)
        {
            using var file = typeof(ManagedCompiler).Assembly.GetManifestResourceStream("Ate.Reference." + name + ".dll")!;
            byte[] bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            hashes.Append(name).Append(ManagedContract.Hash(bytes));
            platform.Add(MetadataReference.CreateFromImage(bytes));
        }
        Check(image.ReferenceHash == ManagedContract.Hash(hashes.ToString()) && image.Compiler == "5.6.0.0",
            "compiler identity and embedded platform");
        CSharpCompilation Original(string name, IReadOnlyDictionary<string, string> documents) =>
            CSharpCompilation.Create(name, documents.Select(pair => CSharpSyntaxTree.ParseText(
                SourceText.From(pair.Value, new UTF8Encoding(false, true), SourceHashAlgorithm.Sha256),
                new CSharpParseOptions(LanguageVersion.CSharp12), pair.Key)), platform,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                    checkOverflow: true, deterministic: true, nullableContextOptions: NullableContextOptions.Enable,
                    generalDiagnosticOption: ReportDiagnostic.Error));

        var probes = instrument ? new ManagedProbes(default) : null;
        byte[] Compare(CSharpCompilation original, string entry, ManagedBinary binary)
        {
            if (probes != null && original.AssemblyName != "BenchSdk") original = probes.Insert(original);
            using var pe = new MemoryStream();
            using var symbols = new MemoryStream();
            var emitted = original.Emit(pe, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            Check(emitted.Success && binary == ManagedBinary.Create(original.AssemblyName!, entry, pe.ToArray(), symbols.ToArray()),
                $"compiler changed {original.AssemblyName} PE, PDB or entry (probes={instrument})");
            return pe.ToArray();
        }

        var sdk = Compare(Original("BenchSdk", new Dictionary<string,string> { ["BenchSdk.g.cs"] = image.SdkSource }),
            "BenchSdk.Adapter", image.Sdk);
        platform.Add(MetadataReference.CreateFromImage(sdk));
        Compare(Original("Meter", ManagedImage.Sources(source, true)), image.Driver.Entry, image.Driver);
        Compare(Original("LoadSweep", ManagedImage.Sources(source, false)), image.Procedure.Entry, image.Procedure);
        if (instrument) return;
        image.Verify(source);

        var broken = source with { Flow = source.Flow.Replace("bench.Nominal", "bench.Missing") };
        var expected = Original("LoadSweep", ManagedImage.Sources(broken, false)).GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select((d, i) =>
            {
                var span = d.Location.GetLineSpan();
                return new ManagedDiagnostic(i + 1, span.Path, span.StartLinePosition.Line + 1,
                    span.StartLinePosition.Character + 1, d.Id, d.GetMessage())
                {
                    SourceStart = d.Location.IsInSource ? d.Location.SourceSpan.Start : null,
                    SourceLength = d.Location.SourceSpan.Length
                };
            }).ToArray();
        try { ManagedCompiler.Diagnose(broken, default); }
        catch (ManagedCompileError error)
        {
            Check(expected.Length > 0 && error.Diagnostics.SequenceEqual(expected), "physical source diagnostics changed");
            return;
        }
        throw new InvalidOperationException("Broken project accepted");
    }
}
