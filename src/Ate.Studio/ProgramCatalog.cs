using System.Text.Json;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Analysis;
using SimpleSharp.TestEngine.Communication;
using SimpleSharp.TestEngine.ScpiSimulation;

namespace Ate;

public sealed record ProductProgram(string Product, int Version, decimal Limit, bool Readback,
    CaptureAction[]? Items = null, SampleWindow Window = SampleWindow.Entire,
    MeasurementLimit[]? Limits = null, int Resistance = 100)
{
    internal bool UsesLoad => Limits?.Any(l => l?.Id is "current" or "power") == true;
    public string Id => $"rms-{Product}";
    public string Label => $"{Product}  /  v{Version}    波形有效值" +
        (Limits is { Length: > 0 } ? $"  +  {Limits.Length} 项" : "");
    public string LimitText => $"RMS 上限    {Limit:F3} V";

    public TestPlanDefinition Definition()
    {
        if (Product is not ("STD" or "PLUS") || Version < 1 || Limit is < 0.001m or > 100m)
            throw new InvalidDataException("产品、版本或 RMS 上限无效。");
        var baseline = ScpiSimulationWorkspace.Definition();
        var children = baseline.Main.Children.ToArray();
        if (Readback)
        {
            var capture = children[0];
            var read = new TestStepDefinition { Id = "readback", TypeId = "scpi.measure", DependsOn = ["power"] };
            children[0] = capture with { Children = [capture.Children[0], read, capture.Children[1] with { DependsOn = ["readback"] }] };
        }
        if (Items is { Length: > 8 } || !Enum.IsDefined(Window)) throw new InvalidDataException("采集参数错误。");
        if (Items is { Length: > 0 })
        {
            var capture = children[0];
            var nodes = capture.Children.SkipLast(1).ToList();
            for (int i = 0; i < Items.Length; i++) nodes.Add(AdditionalSteps.Make(Items[i], i + 1, nodes[^1].Id));
            nodes.Add(capture.Children[^1] with { DependsOn = [nodes[^1].Id] });
            children[0] = capture with { Children = nodes.ToArray() };
        }
        if (Window != SampleWindow.Entire)
        {
            var args = new Dictionary<string, TestBinding>(children[1].Arguments)
            {
                ["start"] = new(TestBindingSource.Literal, TestValue.Numeric(Window == SampleWindow.FirstHalf ? 0 : 128, "count")),
                ["count"] = new(TestBindingSource.Literal, TestValue.Numeric(128, "count"))
            };
            children[1] = children[1] with { Arguments = args };
        }
        var nodesWithLimits = children.ToList();
        var exports = new Dictionary<string, TestExport>(baseline.Main.Exports);
        Metric.Append(Limits, UsesLoad, Resistance, nodesWithLimits, exports);
        return baseline with
        {
            Id = Id, Title = Label, Version = Version,
            Main = baseline.Main with { Children = nodesWithLimits, Exports = exports },
            Inputs = [new("maximumRms", TestValueKind.Number, Unit: "V", Default: TestValue.Numeric((double)Limit, "V"))],
            AllowedRunOverrides = new HashSet<string>()
        };
    }

    // Compile the shape without opening any device. The IO implementation is supplied only by the simulation host.
    public string Validate()
    {
        var registry = new TestRegistry();
        registry.Register(new TestStepRegistration("scpi.power-on", 1, [], [], () => throw new NotSupportedException(),
            RequiredDeviceCapabilities: new Dictionary<string, string> { ["dut"] = "enable" }));
        registry.Register(ScpiTestSteps.Operation("scpi.measure", 1, "meter", ScpiSimulationWorkspace.Measure));
        registry.Register(ScpiTestSteps.Operation("scpi.waveform", 1, "meter", ScpiSimulationWorkspace.Waveform));
        registry.Register(Float64StatisticsStep.Registration());
        AdditionalSteps.Register(registry);
        return registry.Compile(Definition()).ContentId;
    }
}

public sealed record Release(ProductProgram Program, string Hash, DateTimeOffset Published);
public sealed record CatalogState(int Revision, string Selected, Release[] Releases)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Release Active => Latest(Selected);
    public Release Latest(string product) => Releases.Last(r => r.Program.Product == product);
}

public sealed class ProgramCatalog(string storage)
{
    private string PathName => Path.Combine(storage, "programs.json");
    private static Release Freeze(ProductProgram program) => new(program, program.Validate(), DateTimeOffset.UtcNow);

    public CatalogState Read()
    {
        if (!File.Exists(PathName))
            return new(0, "STD", [Freeze(new("STD", 1, 2.5m, false)), Freeze(new("PLUS", 1, 3m, true))]);
        if (new FileInfo(PathName).Length > 8 * 1024 * 1024) throw new InvalidDataException("版本目录超出读取上限。");
        var state = JsonSerializer.Deserialize<CatalogState>(File.ReadAllBytes(PathName))
            ?? throw new InvalidDataException("版本目录为空。");
        if (state.Revision < 0 || state.Selected is not ("STD" or "PLUS") || state.Releases == null ||
            state.Releases.Any(r => r?.Program?.Product is not ("STD" or "PLUS")))
            throw new InvalidDataException("版本目录包含无效产品或修订号。");
        foreach (var product in new[] { "STD", "PLUS" })
        {
            var releases = state.Releases.Where(r => r.Program.Product == product).ToArray();
            if (releases.Length == 0 || releases.Where((r, i) => r.Program.Version != i + 1).Any())
                throw new InvalidDataException("发布历史缺少版本。");
            if (releases[^1].Program.Validate() != releases[^1].Hash) throw new InvalidDataException("发布摘要不匹配。");
        }
        return state;
    }

    public CatalogState Save(CatalogState baseline, string product, ProductProgram? draft = null)
    {
        Directory.CreateDirectory(storage);
        using var lease = new FileStream(PathName + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = Read();
        if (baseline.Revision != current.Revision) throw new InvalidOperationException("版本已变化，请重新进入工程设置。");
        var prior = current.Latest(product);
        if (draft != null && (draft.Product != product || draft.Version != prior.Program.Version + 1))
            throw new InvalidOperationException("草稿版本与当前产品不一致。");
        var next = new CatalogState(current.Revision + 1, product,
            draft == null ? current.Releases : [.. current.Releases, Freeze(draft)]);
        string temp = PathName + ".new";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, next);
            if (file.Length > 8 * 1024 * 1024) throw new InvalidDataException("版本目录已达容量上限。");
            file.Flush(true);
        }
        File.Move(temp, PathName, true);
        return next;
    }

    public static CompiledTestPlan Prepare(ScpiSimulationWorkspace workspace, Release release)
    {
        AdditionalSteps.Register(workspace.Registry);
        var draft = workspace.Plans.SaveDraft(release.Program.Definition(), 0);
        var plan = workspace.Plans.Publish(draft.Definition.Id, draft.Revision);
        if (plan.ContentId != release.Hash) throw new InvalidDataException("执行计划与发布内容不符。");
        return plan;
    }
}
