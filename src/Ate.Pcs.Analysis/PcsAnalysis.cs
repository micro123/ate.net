using Ate.Components;
using Ate.Visual;
using SimpleSharp.TestEngine;
using System.Text.Json;

namespace Ate.Pcs.Analysis;

// This module has no acquisition entry point. It is installed only on hosts that perform these computations.
public sealed class PcsAnalysis : IAteExtension
{
    private static readonly Dictionary<string,PcsItem> Items = PcsCatalog.All
        .Where(i => i.Number != 34 && !PcsLibrary.Manual(i.Number)).ToDictionary(i => PcsLibrary.Key(i.Number));

    private static readonly ExtensionDeclaration Contract = new("pcs.analysis",1,Items.Select(kv =>
    {
        var table = PcsTable.Type(kv.Value.Number);
        return new ExtensionAlgorithm(kv.Key,1,[new("records",table)],[new("result",InspectionResults.Result(table))]);
    }).ToArray());

    public ExtensionDeclaration Declaration => Contract;

    public TestStepRegistration Register(ExtensionAlgorithm algorithm,IExtensionInputs inputs)
    {
        var entry = Contract.Algorithms.Single(a => a.Key == algorithm.Key && a.Version == algorithm.Version);
        return entry.Register(() => new Step(Items[entry.Key],inputs.Table("records"),inputs.Inspection ??
            throw new InvalidDataException("此算法需要冻结的检测数据")));
    }

    public IExtensionType Converter(string typeIdentity) => throw new InvalidDataException("输出只使用公开记录");

    private sealed class Step(PcsItem item,TestValue rows,InspectionInput data) : ITestStep
    {
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (data.Scope.Clause != item.Number.ToString() || data.Section.Node != PcsLibrary.Key(item.Number))
                throw new InvalidDataException("检测工况与算法选择不一致");
            var plan = PcsFiles.Open(data);
            var expected = data.Scope.Expected.Deserialize<PcsCase[]>(VisualProject.Json)!;
            if (context.Inputs["records"].Fields["table"].Text != data.Scope.Table)
                throw new InvalidDataException("记录表引用不符");
            if (!rows.Items.Select(r => r.Fields["caseId"].Text).SequenceEqual(plan.Cases.Select(c => c.Id)))
                throw new InvalidDataException("实参工况与复核依据不一致");
            var raw = Evaluate(plan,item,data.Section,expected,token);
            var results = plan.Review(item,raw,PcsFiles.Checklist(data,item),point =>
            {
                token.ThrowIfCancellationRequested();
                var form = data.Section.Forms.Single(f => f.Key == point.Code);
                if (form.Fields.Length != point.Values.Length) throw new InvalidDataException("专项表单不符");
                return point.Read(plan);
            });
            token.ThrowIfCancellationRequested();
            var state = PcsFinding.Overall(results);
            var output = InspectionResults.Encode(PcsFiles.Lines(results),state,rows);
            return Task.FromResult(new TestStepOutput(new Dictionary<string,TestValue> { ["result"]=output },state));
        }
    }

    private static PcsFinding Pending(string label,string text) =>
        new(label,"复核工况与证据",TestVerdict.Indeterminate,Text:text);

    private static PcsFinding[] Evaluate(PcsPlan plan,PcsItem item,InspectionSection section,PcsCase[] expected,
        CancellationToken token)
    {
        if (plan.Cases.Length == 0)
            return [new($"{section.Method}  {item.Title}",$"34120 §{section.Requirement}",
                TestVerdict.Indeterminate,Text:item.Qualification(plan) ?? "缺少检测记录")];

        var rows = new List<PcsFinding>();
        void Analyze(Action<List<PcsFinding>,PcsSeries> compute)
        {
            foreach (var target in expected)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (plan.Record(rows,target,token) is not { } series) continue;
                    var c = series.Condition;
                    foreach (string channel in plan.RequiredChannels(c))
                    {
                        if (!section.Channels.Contains(channel)) throw new InvalidDataException("目录未声明通道 " + channel);
                        series.Channel(channel);
                    }
                    rows.Add(new(c.Id + "  " + c.Description,c.Capture!.Clock,Text:c.Capture.Source));
                    compute(rows,series);
                }
                catch (InvalidDataException e) { rows.Add(Pending(target.Id,e.Message)); }
            }
        }

        // Reuse the same per-series mathematical kernels as the compatibility reader. The component supplies
        // the scope, ordered expected conditions, applicable modes, checklist and optional specialist forms.
        switch (item.Number)
        {
            case 3: Analyze(plan.AnalyzeStart); break;
            case >=4 and <=9:
                Analyze(plan.AnalyzeInformation);
                rows.Add(Pending(item.Title,"按检查单核实接口、状态含义与原始证据") with { Reviewable=true });
                break;
            case 10: Analyze(plan.AnalyzeOutput); break;
            case 11: Analyze(plan.AnalyzeActive); break;
            case 12 or 13: Analyze(plan.AnalyzeFrequency); break;
            case 14: Analyze(plan.AnalyzeReactive); break;
            case 15: Analyze(plan.AnalyzeOverload); break;
            case 16: Analyze(plan.AnalyzeReversal); break;
            case 17: plan.AnalyzeTransfer(rows,expected,token); break;
            case 18 or 19: plan.AnalyzeRipple(rows,expected,token); break;
            case >=20 and <=24 or 26 or 57: Analyze(plan.AnalyzeQuality); break;
            case 25: Analyze(PcsPlan.AnalyzeFlicker); break;
            case 27 or 28 or 29: plan.AnalyzeRide(rows,expected,token); break;
            case 30 or 31 or 32: Analyze(plan.AnalyzeAdaptation); break;
            case 33: Analyze(plan.AnalyzeIsland); break;
            case 35: AnalyzeLoss(plan,expected,rows,token); break;
            case 36: plan.AnalyzeNoise(rows,expected,token); break;
            case 56: Analyze(plan.AnalyzeAuxiliary); break;
            case 2 or >=37 and <=55: break; // Specialist readings are evaluated by the forms below.
            default: throw new InvalidDataException("未登记此检测项目的复算方法");
        }
        if (rows.Count > 0)
        {
            if (item.Qualification(plan) is { } issue) rows.Add(Pending(item.Title,issue));
            if (item.Number <= 56 && !section.Modes.Contains(plan.Mode) && !(item.Number is 21 or 23 && plan.Mode == "并网型"))
                rows.Add(Pending(item.Title,"请核对此项目在当前运行方式下的适用性"));
            if (plan.Cases.Where(c => c.Capture != null).Select(c => c.Capture!.Source).Distinct().Count() > 1)
                rows.Add(Pending(item.Title,"各工况数据来源不一致"));
            if (plan.Cases.Any(c => !expected.Any(p => PcsPlan.Matches(c,p))))
                rows.Add(Pending(item.Title,"有额外或已修改工况，请复核适用性"));
        }
        else if (item.Qualification(plan) is { } qualification) rows.Add(Pending(item.Title,qualification));
        else rows.Add(Pending(item.Title,"缺少标准项目的检查证据") with { Reviewable=true });
        if (plan.Cases.Any(c => c.Capture?.Source == "回环")) rows.Add(Pending(item.Title,"本机回环仅验证通信"));
        if (plan.Cases.Any(c => c.Capture?.Timing != null && c.Input?.Protocol != PcsProtocol.TimedTcp))
            rows.Add(Pending(item.Title,"接收时刻无法证明仪器硬件同步"));
        plan.AddRules(rows,item.Number,token);
        return rows.ToArray();
    }

    private static void AnalyzeLoss(PcsPlan plan,PcsCase[] expected,List<PcsFinding> rows,CancellationToken token)
    {
        foreach (var group in expected.GroupBy(c => c.Mode == "待机"))
        {
            string label = group.Key ? "最大待机损耗" : "最大空载损耗";
            double limit = group.Key ? .5 : .8;
            var sources = new HashSet<string>();
            var results = new List<(string Id,double Value)>();
            foreach (var target in group)
            {
                try
                {
                    if (plan.Record(rows,target,token) is not { } series) continue;
                    var c = series.Condition;
                    var source = c.Capture!.Source;
                    sources.Add(source);
                    string prefix = $"{c.Id} {c.Mode} {c.DcV:G} V ";
                    double Mean(string name)
                    {
                        token.ThrowIfCancellationRequested();
                        double value = PcsSeries.Mean(series.Window(name));
                        rows.Add(new(prefix+name,source+" · 10 min 均值",Value:value,Unit:"kW"));
                        return value;
                    }
                    double ac=Mean("Pac"),dc=Mean("Pdc"),aux=Mean("Paux");
                    if (aux < 0) throw new InvalidDataException("请核对辅助功率方向");
                    double loss = (ac+dc+aux)/plan.RatedKW*100;
                    if (loss < 0 || c.Mode == "空载充电" && ac <= 0 || c.Mode == "空载放电" && ac >= 0)
                        throw new InvalidDataException("损耗按流入为正，检查功率符号");
                    if (!double.IsFinite(loss)) throw new InvalidDataException("计算结果无效");
                    rows.Add(new(prefix+"损耗","(Pdc + Pac + Paux) / Pn",Value:loss,Unit:"%"));
                    results.Add((c.Id,loss));
                }
                catch (InvalidDataException e) { rows.Add(Pending(target.Id,e.Message)); }
            }
            if (sources.Count > 1) rows.Add(Pending(label,"来源不一致，不能混合选取极值"));
            else if (results.Count == group.Count())
            {
                var best = results.MaxBy(r => r.Value);
                rows.Add(new($"{label} · {best.Id} · {sources.Single()}",$"8.1.12 ≤ {limit:G}%",
                    best.Value <= limit ? TestVerdict.Pass : TestVerdict.Fail,best.Value,"%"));
            }
        }
    }

    public static ComponentLibrary Stage(string directory)
    {
        var module = ExtensionStore.Stage(new PcsAnalysis(),directory);
        return PcsLibrary.Create(module);
    }

    public static int Main(string[] args)
    {
        if (args is not ["--stage",var directory])
        {
            Console.Error.WriteLine("使用 --stage <输出目录> 生成独立分析模块与检测目录包");
            return 2;
        }
        var catalog = Stage(Path.Combine(directory,"extensions"));
        catalog.Save(Path.Combine(directory,"PCS.atelib"));
        Console.WriteLine($"{catalog.Pin()}   SHA-256 {catalog.Pin().Digest}");
        return 0;
    }
}
