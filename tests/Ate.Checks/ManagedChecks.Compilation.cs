using Ate;
using Ate.Scripts;
using System.Text.Json;

internal static partial class ManagedChecks
{
    private static void Reject<T>(Action operation, string message) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new InvalidOperationException("C# expected rejection: " + message);
    }

    private static void CompileError(ScriptProject source, string id, string file = "LoadSweep.cs")
    {
        try { _ = ManagedCompiler.Build(source, default); }
        catch (ManagedCompileError error)
        {
            Check(error.Diagnostics.Any(d => d.Code == id && d.File == file && d.Line > 0 && d.Column > 0),
                $"expected {id} in {file}, got {error.Message}");
            return;
        }
        throw new InvalidOperationException($"Expected {id} in {file}");
    }

    private static void CheckCompilation(string root, ScriptProject source, ManagedImage image)
    {
        const string snippet = "// 设备\r\nawait bench.Meter.ReadAsync(\"//读数\", 0.5); /* end */";
        var colors = SourceSyntax.ScanCSharp(snippet).Select(s => (snippet[s.Start..s.End], s.Kind));
        Check(colors.SequenceEqual([
            ("// 设备", SyntaxKind.Comment), ("await", SyntaxKind.Keyword), ("Meter", SyntaxKind.Property),
            ("ReadAsync", SyntaxKind.Function), ("\"//读数\"", SyntaxKind.String), ("0.5", SyntaxKind.Number),
            ("/* end */", SyntaxKind.Comment)
        ]), "C# token colors and UTF-16 source offsets");
        var lab = LabPlan.Parse(source.Lab!);
        ScriptProject Flow(string before, string after) => source with { Flow = source.Flow.Replace(before, after) };
        const string setup = "await bench.SetVoltageAsync(bench.Nominal, token);";
        CompileError(Flow("var voltage", "Amperes voltage"), "CS0029");
        CompileError(Flow("bench.Nominal", "new Amperes(5)"), "CS1503");
        CompileError(Flow("bench.Nominal", "bench.Missing"), "CS1061");
        CompileError(Flow("await bench.SetVoltage", "bench.SetVoltage"), "CS4014");
        CompileError(Flow(setup, "if (points.Count > 100) await bench.SetVoltageAsync(new Amperes(1), token);\n" + setup), "CS1503");
        CompileError(Flow(setup, "var pending = bench.SetVoltageAsync(bench.Nominal, token); await pending;"), "ATE1005");
        CompileError(Flow("bench.Nominal", "new Volts(31)"), "ATE1006");
        CompileError(Flow(setup, "if (System.Environment.ProcessorCount > 0) " + setup), "ATE1007");
        CompileError(Flow(setup, "await Task.WhenAll(Task.CompletedTask);\n" + setup), "ATE1004");
        CompileError(Flow("public sealed class", "internal sealed class"), "ATE1001");
        CompileError(Flow(setup, "#line 88\n" + setup), "ATE1002");
        CompileError(source with { Driver = source.Driver.Replace("new Volts(", "new Amperes(") }, "CS0029", "Meter.cs");
        CompileError(source.AddFile("lib/Bad.cs", "class Broken { int F() => true; }"), "CS0029", "lib/Bad.cs");
        var prefix = Flow("bench.MeasureVoltageAsync", "bench.MeasureVol");
        var pos = prefix.Flow.IndexOf("MeasureVol", StringComparison.Ordinal);
        Check(ManagedCompiler.Complete(prefix, 2, pos, "MeasureVol").SequenceEqual(["MeasureVoltageAsync"]),
            "semantic completion on incomplete IBench call");
        Check(ManagedCompiler.Complete(prefix, 2, pos, "").Contains("CheckOutputAsync"), "generated completion");

        var customized = lab with
        {
            Routes = [lab.Routes[0] with { Role = "main-rail" }, lab.Routes[1], lab.Routes[2] with { Role = "Dmm2" }],
            Library = [lab.Library[0] with { Name = "Dc-12", Role = "Dmm2" }],
            Sequence = lab.Sequence.Select(s => s with { Item = "Dc-12" }).ToArray()
        };
        var edited = source with { Lab = customized.Text() };
        CompileError(edited, "CS1061", "TestItems.cs");
        edited = edited with
        {
            Flow = edited.Flow.Replace("bench.SetVoltage", "bench.Main_rail.SetVoltage").Replace("bench.Measure", "bench.Dmm2.Measure"),
            Items = edited.Items.Replace("CheckOutputAsync", "CheckDc_12Async")
        };
        CheckEditorSession(source, edited);
        var derived = ManagedCompiler.Build(edited, default);
        Check(derived.Sdk.DllHash != image.Sdk.DllHash && derived.BindingHash != image.BindingHash &&
            derived.SdkSource.Contains("IMultimeter Dmm2") && derived.SdkSource.Contains("CheckDc_12Async"), "SDK regeneration");
        var rebound = ScriptBench.RunManagedAsync(root, edited, derived, "B", "CS-ROLE", default, "Rebound").GetAwaiter().GetResult();
        Check(rebound.Result.Verdict == SimpleSharp.TestEngine.TestVerdict.Pass &&
            rebound.Result.Steps[0].Outputs["command"].Text == "Dmm2.read", "SDK and runtime role mapping");
        foreach (var invalid in new[]
        {
            lab with { Routes = [lab.Routes[0] with { Role = "station" }, ..lab.Routes[1..]] },
            lab with { Routes = [lab.Routes[0] with { Unit = "A" }, ..lab.Routes[1..]] },
            lab with { Library = [lab.Library[0], lab.Library[0] with { Name = "output" }] },
            lab with { Sequence = lab.Sequence.Select(s => s with { Enabled = false }).ToArray() },
            lab with { Nominal = 31 }, lab with { SdkVersion = ScriptSdk.Version }
        })
            Reject<InvalidDataException>(() => ManagedCompiler.Build(source with { Lab = invalid.Text() }, default), "invalid DC/1");
        Reject<InvalidDataException>(() => source.AddFile("lib/Mixed.js", "").CheckSize(), "mixed JS file");
        Reject<InvalidDataException>(() => Templates.Example().AddFile("lib/Mixed.cs", "").CheckSize(), "mixed C# file");
        Reject<InvalidDataException>(() => source.AddFile("BenchSdk.g.cs", ""), "generated document");
        Reject<InvalidDataException>(() => source.AddFile("lib/Big.cs", new string('x', 65537)).CheckSize(), "file cap");

        var project = source.AddFile("drivers/Commands.cs",
            "public sealed class Commands { public const string Voltage = \"MEAS:VOLT?\"; }")
            .AddFile("lib/Math.cs", "using BenchSdk; public static class Maths { public static Watts Power(Volts v, Amperes a) => v * a; }");
        project = project with
        {
            Driver = project.Driver.Replace("\"MEAS:VOLT?\"", "Commands.Voltage"),
            Items = project.Items.Replace("voltage * current", "Maths.Power(voltage, current)")
        };
        var path = Path.Combine(root, "MixedLibraries");
        project.Create(path);
        var marker = Path.Combine(path, "ate.csharp.json");
        File.AppendAllText(marker, "\n");
        Check(ScriptProject.Read(path) == project, "reopen with extra .cs sources and whitespace");
        var binaries = ManagedCompiler.Build(project, default);
        Check(binaries.Driver.Dll != image.Driver.Dll && binaries.Procedure.Dll != image.Procedure.Dll &&
            binaries.Sdk == image.Sdk, "driver and procedure sources");
        var changed = project with { Driver = project.Driver + "\n// driver change\n" };
        changed.Save(path, project);
        Check(ScriptProject.Read(path) == changed && ManagedCompiler.Build(changed, default).Procedure == binaries.Procedure,
            "driver replacement changed independent procedure");
        Reject<IOException>(() => project.Save(path, project), "external change ignored");
        File.WriteAllText(marker, "{\"Format\":\"ATE.NET/CSharpProject/2\"}");
        Reject<InvalidDataException>(() => ScriptProject.Read(path), "unsupported project version");

        var release = Publisher.Publish(root, "Modules", 0, project, default);
        Check(release.Managed == binaries && release == ScriptRelease.At(root, "Modules", 1), "snapshot storage");
        Reject<InvalidOperationException>(() => Publisher.Publish(root, "Modules", 0, project, default), "concurrent publish");
        Reject<ManagedCompileError>(() => Publisher.Publish(root, "Modules", 1, prefix, default), "last good fallback");
        Check(ScriptRelease.Latest(root, "Modules") == release, "failed publish consumed version");
        string package = Path.Combine(root, "Modules.atepkg");
        Publisher.Export(root, "Modules", 1, package);
        Check(RunPackage.Open(package).Release == release, "frozen library snapshot");
        Reject<IOException>(() => Publisher.Export(root, "Modules", 1, package), "overwrite package");

        byte[] Encode(string format, ScriptRelease frozen) => JsonSerializer.SerializeToUtf8Bytes(
            new RunPackage.Envelope(format, frozen, RunPackage.Checksum(frozen)));
        void RefuseImage(ManagedImage wrong)
        {
            // Recalculate both outer digests to exercise the verifier inside the envelope.
            var modified = release with { Managed = wrong, ImageHash = ManagedContract.Hash(JsonSerializer.SerializeToUtf8Bytes(wrong)) };
            Reject<InvalidDataException>(() => RunPackage.FromSnapshot(Encode(ManagedImage.Format, modified)), "malformed compiled image");
        }
        RefuseImage(binaries with { Contract = "DC/2" });
        RefuseImage(binaries with { Compiler = "99.0.0.0" });
        RefuseImage(binaries with { BindingHash = derived.BindingHash });
        RefuseImage(binaries with { SdkSource = derived.SdkSource });
        RefuseImage(binaries with { Procedure = image.Procedure });
        RefuseImage(binaries with { Driver = binaries.Driver with { Pdb = image.Driver.Pdb, PdbHash = image.Driver.PdbHash } });
        RefuseImage(binaries with { Driver = binaries.Driver with { Entry = "Commands" } });
        RefuseImage(binaries with { Driver = binaries.Driver with { Dll = "not a DLL" } });
        RefuseImage(binaries with { Sdk = binaries.Procedure });
        Reject<InvalidDataException>(() => RunPackage.FromSnapshot(Encode(RunPackage.Format, release)), "format mismatch");
        Reject<InvalidDataException>(() => RunPackage.FromSnapshot(Encode(ManagedImage.Format,
            release with { Managed = null, ImageHash = null })), "missing image");
        var js = Templates.Example();
        var legacy = new ScriptRelease("Legacy", 1, js, js.Digest());
        Check(RunPackage.FromSnapshot(Encode(RunPackage.Format, legacy)).Release == legacy, "legacy JS envelope");
        Reject<InvalidDataException>(() => RunPackage.FromSnapshot(Encode(RunPackage.Format,
            legacy with { Managed = image, ImageHash = release.ImageHash })), "JS cannot include a worker image");
        Reject<InvalidDataException>(() => ScriptBench.RunManagedAsync(root, changed, binaries, "A", "STALE", default,
            "Modules").GetAwaiter().GetResult(), "stale build ran with new source");
        Console.WriteLine("C# compilation, diagnostics, SDK regeneration, independent modules, snapshots and package rejection verified.");
    }
}
