using Ate.Collaboration;
using Ate.Visual;
using static Ate.Workflows.WorkflowJson;

namespace Ate.Workflows;

internal sealed record DomainField(string Key, string Title, bool Required = false, string[]? Choices = null);
internal sealed record DomainAction(string Key, string Title, string Kind, string Unit = "", string Role = "");
internal sealed record FlowRecipe(string Title, PlanStep[] Steps);
internal sealed record ReviewGate(string Id, string Title, string Instruction, string Before);
internal sealed record RouteStage(string Stage, string Next, string? OnReject = null, string? Instruction = null);
internal sealed record WorkflowRoute(string Id, string Title, RouteStage[] Steps);
internal sealed record WorkflowTemplate(string Id, int Version, string Title, string Extract, string Design,
    DomainAction[] Actions, FlowRecipe[] Recipes, DomainField[]? RequirementFields = null,
    DomainField[]? FlowFields = null, ReviewGate[]? Gates = null, bool IncludeBuiltins = true,
    bool RequireCoverage = false, ProjectLayout Layout = ProjectLayout.Combined, WorkflowRoute[]? Routes = null)
{
    // A domain maps its own terms to a closed set of simulation primitives. The mapping,
    // including recipes, is frozen with each workflow and never resolved from an assembly name.
    internal static readonly BlockKind[] Supported = [..FlowEdits.Kinds, BlockKind.Wait, BlockKind.Capture,
        BlockKind.Span, BlockKind.Rms, BlockKind.Mean, BlockKind.Minimum, BlockKind.Maximum, BlockKind.StdDev];
    internal static string FixedUnit(BlockKind kind) => kind switch
    {
        BlockKind.Capture => "V", BlockKind.Wait => "ms", _ => FlowEdits.FixedUnit(kind)
    };
    internal static string[] Parameters(BlockKind kind) => kind switch
    {
        BlockKind.Check => ["input","rule"],
        BlockKind.Report => ["input","unit","rule?"],
        BlockKind.ErrorPercent => ["input","value","rule"],
        BlockKind.Wait or BlockKind.Capture => ["value"],
        _ when Signals.WaveInput(kind) => ["input"],
        _ => FlowEdits.Parameters(kind)
    };
    internal static BlockKind Kind(DomainAction action) =>
        Enum.TryParse<BlockKind>(action.Kind, out var k) && k.ToString() == action.Kind && Supported.Contains(k)
            ? k : throw new InvalidDataException("模板包含未开放的动作类型 " + action.Kind);
    internal DomainAction[] Catalog() => IncludeBuiltins
        ? [..Actions, ..Supported.Select(k => new DomainAction(k.ToString(),VisualDesk.Label(k),k.ToString(),FixedUnit(k)))]
        : Actions;

    internal void Check()
    {
        Key(Id,"领域标识");
        Require(Version is > 0 and <= 1_000_000 && Enum.IsDefined(Layout),"模板版本或输出布局无效");
        Text(Title,64,"模板名称");
        Text(Extract,2048,"条款提取说明",lines:true);
        Text(Design,2048,"流程设计说明",lines:true);
        Unique(Actions,IncludeBuiltins ? 0 : 1,64,a => a.Key,"领域动作");
        var catalog = Catalog();
        Unique(catalog,1,128,a => a.Key,"动作");
        foreach (var action in Actions)
        {
            var kind = Kind(action);
            Text(action.Title,64,"动作名称");
            Text(action.Role,48,"角色",true);
            Text(action.Unit,32,"单位",true);
            var unit = FixedUnit(kind);
            Require(action.Unit == "" || (unit == "" ? Parameters(kind).Contains("unit") || kind == BlockKind.Check : unit == action.Unit),
                $"动作 {action.Key} 与基础类型的单位不匹配");
        }
        foreach (var fields in new[] { RequirementFields, FlowFields })
        {
            Unique(fields ?? [],0,12,f => f.Key,"领域字段");
            foreach (var f in fields ?? [])
            {
                Text(f.Title,48,"字段标题");
                if (f.Choices == null) continue;
                Require(f.Choices.Length is > 0 and <= 24 && f.Choices.Distinct().Count() == f.Choices.Length,"字段候选项重复或过多");
                foreach (var choice in f.Choices) Text(choice,80,"字段选项");
            }
        }
        Unique(Gates ?? [],0,12,g => g.Id,"审核环节");
        Unique(Routes ?? [],0,8,r => r.Id,"工作流路径");
        foreach (var route in Routes ?? []) WorkflowGuide.Check(route);
        foreach (var gate in Gates ?? [])
        {
            Text(gate.Title,64,"审核标题");
            Text(gate.Instruction,512,"审核要求",lines:true);
            Require(gate.Before is "extract" or "design" or "generate","审核环节必须位于 extract、design 或 generate 前");
        }
        Require(Recipes.Length <= 16 && Recipes.All(r => r != null),"最多支持 16 个流程配方");
        foreach (var recipe in Recipes)
        {
            Text(recipe.Title,64,"配方名称");
            Unique(recipe.Steps,1,64,s => s.Id,"配方步骤");
            foreach (var step in recipe.Steps)
            {
                Require(step.Rule is "" or "$" && catalog.Any(a => a.Key == step.Action),"配方动作未登记或判据未使用 $ 引用当前条款");
                WorkflowRules.StepShape(step with { Rule = step.Rule == "$" ? "item" : "" });
            }
        }
        Require(Bytes(this).Length <= 128 * 1024,"领域模板超过 128 KiB");
    }

    internal TestFlow Instantiate(int index, TestRequirement requirement, string id)
    {
        var recipe = Recipes[index];
        return new(id,requirement.Title,[requirement.Id],recipe.Steps.Select(s =>
            s with { Rule = s.Rule == "$" ? requirement.Id : "" }).ToArray());
    }

    internal static readonly WorkflowTemplate General = new("general",1,"标准与规格书",
        "按原文提取适用性、技术要求、试验方法和判据。分别引用要求及方法的出处，缺失资料写入 missing。",
        "按已确认的要求设计独立流程。检查步骤用 rule 引用条款编号。未知参数不得猜测，仿真假设写入步骤说明。",
        [], [new("测量直流电压",[
            new("read","Read","读取仿真电压"),new("verify","Check","核对电压",Input:"read",Rule:"$")])]);

    internal static readonly WorkflowTemplate Power = General with
    {
        Id="dc", Title="直流电源 · 负载扫描",
        Extract="核对额定输入、负载工况、调节范围、单位及环境条件。电压判据与负载点分别记录出处。",
        Design="一个测项可拆为多组负载工况。先设负载再采集电压，给出重复次数依据，限值引用审核条款。",
        Actions=[new("SetCurrent","设定负载电流","Load","A","电子负载"),
            new("MeasureV","测量输出电压","Read","V","电压表"),new("CheckV","核对输出电压","Check","V")],
        Recipes=[new("分点测量输出电压",[
            new("amps","Sweep","负载工况",Unit:"A",Points:[0,0.5,1],Note:"示例工况，请按文件核对"),
            new("load","SetCurrent","设置负载","amps","amps"),
            new("repeat","Repeat","重复测量","amps",Value:1,Note:"模板示例次数"),
            new("v","MeasureV","读取输出电压","repeat"),
            new("test","CheckV","核对输出电压","repeat","v",Rule:"$")])],
        RequirementFields=[new("mode","运行模式",false,["恒压","恒流"])],
        FlowFields=[new("fixture","夹具标识")]
    };

    internal static readonly WorkflowTemplate Wave = General with
    {
        Id="wave", Title="信号分析 · 波形判定",
        Extract="提取波形类型、采样与窗口要求、幅值单位和统计方法。缺少信息时标记待补充。",
        Design="使用仿真波形，区分峰峰值与有效值。不得将仿真幅度当作真实读数。",
        IncludeBuiltins=false,
        Actions=[new("Acquire","采集仿真正弦波","Capture","V","示波器"),
            new("PeakToPeak","峰峰值","Span"),new("Effective","有效值","Rms"),new("Verify","幅值判定","Check","V")],
        Recipes=[new("测量峰峰值",[new("signal","Acquire","仿真正弦波",Value:0.01,Note:"仅作演示，需核对仿真幅值"),
            new("vpp","PeakToPeak","计算峰峰值",Input:"signal"),new("test","Verify","峰峰值判定",Input:"vpp",Rule:"$")])],
        FlowFields=[new("channel","信号通道",true,["CH1","CH2"])],
        Gates=[new("sampling","复核采样方法","确认虚拟波形与实际采样要求的差异，记录复核意见。","generate")]
    };
}
