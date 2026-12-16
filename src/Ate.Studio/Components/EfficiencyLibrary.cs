using Ate.Components;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate;

// The Studio sample authors data and a declaration. The released flow needs no PCS implementation.
internal static class EfficiencyLibrary
{
    private static OutputType Number(string unit) => OutputType.Basic(OutputKind.Number,unit);
    private static OutputType Text => OutputType.Basic(OutputKind.Text);
    private static OutputType Cases => new("pcs","power",1,OutputKind.Table)
    {
        RowKey="caseId",StableRows=true,Fields=[
            new("caseId","工况",OutputType.Basic(OutputKind.Identifier)),new("mode","方向",Text),
            new("dcV","直流电压",Number("V")),new("level","功率档位",Number("%")),
            new("period","周期",Number("ms")),new("duration","持续时间",Number("ms")),
            new("initial","初始设定",Number("kW")),new("target","目标通道",Text),
            new("events","指令数",Number("count")),new("source","来源",Text,Nullable:true),
            new("sampleCount","采样点",Number("count")),
            new("Pac","交流功率",OutputType.Channel("kW"),Nullable:true),
            new("Pdc","直流功率",OutputType.Channel("kW"),Nullable:true),
            new("Paux","辅助功率",OutputType.Channel("kW"),Nullable:true)
        ]
    };

    internal static ComponentLibrary Create()
    {
        var table = Cases;
        var details = table with
        {
            Key="efficiencyCases",
            Fields=[..table.Fields!,new("meanPac","交流均值",Number("kW"),Nullable:true),
                new("meanPdc","直流均值",Number("kW"),Nullable:true),new("meanPaux","辅助均值",Number("kW"),Nullable:true),
                new("eta","效率",Number("%"),Nullable:true),new("problem","复核原因",Text)]
        };
        var type = new OutputType("pcs","efficiency",1,OutputKind.Record)
        {
            Fields=[new("chargeMax","最大充电效率",OutputType.Reading("%")),
                new("dischargeMax","最大放电效率",OutputType.Reading("%")),
                new("verdict","整项结论",OutputType.Basic(OutputKind.Verdict)),new("cases","工况明细",details)]
        };
        var program = new ConditionProgram("records","cases","verdict","problem","source","period","duration","sampleCount",
            "mode","dcV","maxDc","minDc",[new("maxDc"),new("maxDc","minDc"),new("minDc")],
            [new("level",TestValue.Numeric(100,"%")),new("period",TestValue.Numeric(200,"ms")),
                new("duration",TestValue.Numeric(600000,"ms")),new("initial",TestValue.Numeric(0,"kW")),
                new("events",TestValue.Numeric(0,"count")),new("target",TestValue.String("Pac"))],
            [new("Pac","meanPac",0,600000),new("Pdc","meanPdc",0,600000),new("Paux","meanPaux",0,600000)],
            [new("充电","chargeMax","最大充电效率",[
                 new("input",BlockKind.Add,["meanPac","meanPaux"],"kW"),
                 new("eta",BlockKind.Ratio,["meanPdc","input"],"%")],"eta","Pdc / (Pac + Paux)"),
             new("放电","dischargeMax","最大放电效率",[
                 new("input",BlockKind.Add,["meanPdc","meanPaux"],"kW"),
                 new("eta",BlockKind.Ratio,["meanPac","input"],"%")],"eta","Pac / (Pdc + Paux)")],
            [new("meanPaux","请核对辅助功率方向",0),
             new("meanPac","效率按功率正值计算，检查方向和分母",0,ExcludeMinimum:true),
             new("meanPdc","效率按功率正值计算，检查方向和分母",0,ExcludeMinimum:true),
             new("input","效率无效，请核对功率与单位",0,ExcludeMinimum:true),
             new("eta","效率无效，请核对功率与单位",0,100)],
            "category",[new("A1",96),new("A2",96),new("B1",96),new("B2",95),new("B3",94)],"8.1.11");
        var node = new ComponentDefinition("efficiency","效率检测",
            [new("category","产品类别",OutputType.Basic(OutputKind.Choice) with { Choices=[..PcsCatalog.Categories] },TestValue.String("B2")),
             new("maxDc","直流上限",Number("V"),TestValue.Numeric(900,"V"),double.Epsilon),
             new("minDc","直流下限",Number("V"),TestValue.Numeric(600,"V"),double.Epsilon),
             new("records","功率工况",table)],[new("result","效率结果",type,"result")],[])
        {
            Clause="34",Conditions=program,View=Template(type)
        };
        return new("pcs",1,"储能变流器 · 效率",[node]);
    }

    private static ViewTemplate Template(OutputType type)
    {
        var input = new TemplateInput("result",type);
        var p = input.Port;
        PageView Widget(string key,string title,ViewSelection binding,int x,int y,int w,int h,string? view=null,int? digits=null) =>
            PageView.Create(key,title,p,binding,x,y,view,w,h) with { Precision=digits };
        return new("efficiency","效率与功率趋势",1,[input],[
            Widget("charge","最大充电效率",ViewSelection.For(p,"chargeMax"),0,0,4,2,digits:2),
            Widget("discharge","最大放电效率",ViewSelection.For(p,"dischargeMax"),4,0,4,2,digits:2),
            Widget("state","整项结论",ViewSelection.For(p,"verdict"),8,0,4,2),
            Widget("conditions","工况明细",ViewSelection.For(p,"cases",columns:["caseId","mode","dcV","meanPdc","eta","sampleCount"]),
                0,2,12,3,digits:4),
            Widget("dcTrend","直流功率",ViewSelection.For(p,"cases.Pdc",rows:[new("cases","conditions")],window:new(180,210,"s")),
                0,5,12,3,"trend",3)
        ]);
    }

    internal static VisualProject Example(PcsPlan? source=null,bool twice=false)
    {
        source ??= new PcsPlan().SimulateMissing(34);
        var project = new VisualProject("Efficiency",[]) { FaultStation="",Model="PCS",Template=ReportTemplate.Default }.Reference(Create());
        var next = Add(project,source,"initial","效率检测 · 初测");
        if (twice) next = Add(next,source,"retest","效率检测 · 复测");
        var pages = next.Blocks.Select(b => next.InsertView(b,new ViewPage(b.Id,b.Title,[]),"power",0,0)).ToArray();
        return next.WithDisplay(new(pages,[]));
    }

    internal static VisualProject Add(VisualProject project,PcsPlan source,string id,string title)
    {
        string tableKey = id + "Cases";
        var table = Import(source,tableKey);
        var next = project with { Tables=[..project.Tables ?? [],table] };
        var b = ComponentAuthor.Instance(next,"pcs","efficiency",id,bindings:[
            ..table.Parameters.Select(p => new Connection(p.Parameter,Value:p.Expected)),
            new("records",Table:table.Key)]) with { Title=title };
        return (next with { Blocks=[..next.Blocks,b] }).WithSchema();
    }

    internal static RecordSet Import(PcsPlan plan,string key)
    {
        plan.Validate();
        var cases = plan.Cases.Where(c => c.Item == 34).ToArray();
        if (cases.Any(c => c.Rules.Length != 0) || plan.Evidence.Any(e => PcsCheck.For(34).Any(c => c.Id == e.CheckId)) ||
            plan.MeasurementsFor(34).Any())
            throw new InvalidDataException("工况另有自定义判据或人工证据，请保留原完整方案及其复核范围");
        var captures = new List<SignalRecord>();
        var warnings = new List<string>();
        TestValue Row(PcsCase c)
        {
            var cap = c.Capture;
            if (cap != null)
            {
                var timing = cap.Timing;
                captures.Add(new(c.Id,cap.Source,cap.Clock,cap.SourceHash,cap.ConditionHash,c.Count,cap.StartMs,c.PeriodMs,
                    cap.Mapping.Select(m => new SignalColumn(m.Channel,PcsCapture.Channels[m.Channel],m.Source,m.Unit,m.Scale,m.Offset)).ToArray(),
                    cap.Data.ToArray(),cap.Checksum,timing == null ? null : new(timing.Recipe,timing.Started,timing.Times.ToArray(),
                        timing.Hash,timing.MaxErrorMs,c.Input!.TolerancePercent)));
            }
            TestValue Channel(string name) => cap?.Mapping.Any(m => m.Channel == name) == true
                ? TestValue.String($"{key}/{c.Id}/{name}") : TestValue.Null;
            return TestValue.Record(new Dictionary<string,TestValue>
            {
                ["caseId"]=TestValue.String(c.Id),["mode"]=TestValue.String(c.Mode),["dcV"]=TestValue.Numeric(c.DcV,"V"),
                ["level"]=TestValue.Numeric(c.Level,"%"),["period"]=TestValue.Numeric(c.PeriodMs,"ms"),
                ["duration"]=TestValue.Numeric(c.DurationMs,"ms"),["initial"]=TestValue.Numeric(c.Initial,"kW"),
                ["target"]=TestValue.String(c.TargetChannel),["events"]=TestValue.Numeric(c.Events.Length,"count"),
                ["source"]=cap == null ? TestValue.Null : TestValue.String(cap.Source),
                ["sampleCount"]=TestValue.Numeric(cap == null ? 0 : c.Count,"count"),
                ["Pac"]=Channel("Pac"),["Pdc"]=Channel("Pdc"),["Paux"]=Channel("Paux")
            });
        }
        if (cases.Any(c => c.Capture?.Source == "回环")) warnings.Add("本机回环仅验证通信");
        if (cases.Any(c => c.Capture?.Timing != null && c.Input?.Protocol != PcsProtocol.TimedTcp))
            warnings.Add("接收时刻无法证明仪器硬件同步");
        if (cases.Any(c => c.Capture is { Source:not "仿真" }))
            warnings.AddRange(plan.Review(PcsCatalog.Item(34),[]).Where(f => f.Verdict == TestVerdict.Indeterminate)
                .Select(f => f.Name + " · " + f.Text));
        var rows = TestValue.List(cases.Select(Row));
        var table = new RecordSet(key,"效率记录 · " + plan.Category,Cases,rows,captures.ToArray())
        {
            Scope=plan.ReviewScope(34),Warnings=warnings.ToArray(),
            Parameters=[new("category",TestValue.String(plan.Category)),new("maxDc",TestValue.Numeric(plan.MaxDcV,"V")),
                new("minDc",TestValue.Numeric(plan.MinDcV,"V"))]
        };
        return table with { BindingHash=table.Basis() };
    }
}
