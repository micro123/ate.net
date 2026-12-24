using System.Globalization;

namespace Ate.Visual;

public static partial class VisualRun
{
    private sealed record Instruction(Block Node, double Argument, int Index)
    {
        public int Exit { get; set; }
        internal Instruction? Parent { get; init; }

        internal VisualPosition Position()
        {
            var callers = new Stack<string>();
            int? exit = null;
            for (var scope = Parent; scope != null; scope = scope.Parent)
            {
                callers.Push(scope.Node.Id);
                if (scope.Node.Kind is BlockKind.Group or BlockKind.Call) exit ??= scope.Exit;
            }
            return new(Index, Exit, exit ?? Parent?.Exit, callers.ToArray());
        }
        internal DataFiles.AxisPoint[] Axes { get; init; } = [];
    }

    private sealed class LoopJumps
    {
        internal readonly List<Instruction> Breaks = [];
        internal readonly List<Instruction> Continues = [];
    }

    // Local field constraints also apply while the editor is still assembling the graph.
    internal static double[] CheckParameters(Block b)
    {
        if (string.IsNullOrWhiteSpace(b.Title) || b.Title.Length > 64)
            throw new InvalidDataException("显示名称不能为空，最多 64 个字符");
        if (!double.IsFinite(b.Value) || !double.IsFinite(b.Low) || !double.IsFinite(b.High))
            throw new InvalidDataException("请填写有限数值");
        if ((b.Judge || b.Condition) && b.Low > b.High) throw new InvalidDataException("下限不能高于上限");
        if (b.Kind == BlockKind.Window && (b.Low < 0 || b.Low >= b.High))
            throw new InvalidDataException("截取区间应从非负时刻开始，终点须大于起点");
        b.Sampling?.Validate();
        if (b.Kind == BlockKind.ErrorPercent && b.Value == 0) throw new InvalidDataException("参考值不能为零");
        if (b.Kind == BlockKind.Wait && b.Value is < 0 or > 86400000)
            throw new InvalidDataException("等待时长应为 0 至 86400000 ms");
        if (b.Kind == BlockKind.Repeat)
        {
            if (!double.IsInteger(b.Value) || b.Value is < 1 or > 128)
                throw new InvalidDataException("重复次数应为 1 至 128 的整数");
            return Enumerable.Range(1, (int)b.Value).Select(x => (double)x).ToArray();
        }
        if (b.Kind != BlockKind.Sweep) return [];
        var points = b.Values.Split([',','，'], StringSplitOptions.TrimEntries);
        if (points.Length > 128) throw new InvalidDataException("单次遍历最多 128 点");
        var values = new double[points.Length];
        for (int i = 0; i < points.Length; i++)
            if (!double.TryParse(points[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
                throw new InvalidDataException($"{b.Title} 第 {i + 1} 个遍历值无效");
        return values;
    }

    // Expand finite sweeps at publish time. A branch only jumps forward within its enclosing list.
    private static Instruction[] Compile(VisualProject project)
    {
        project.Validate();
        Components.ComponentRules.CheckCalls(project);
        project.Display?.Check(project);
        foreach (var d in project.Devices) SimDriver.CheckPort(d, true);
        var disabled = project.DisabledSteps();
        var active = project.Blocks.Where(b => !disabled.Contains(b.Id)).ToArray();
        PanelActions.CheckSequence(project, active);
        foreach (var b in active)
        {
            if (disabled.Contains(b.Input)) throw new InvalidDataException($"“{b.Title}”依赖已禁用的步骤 {b.Input}");
            if (b.InputB is { } second && disabled.Contains(second))
                throw new InvalidDataException($"“{b.Title}”依赖已禁用的步骤 {second}");
        }
        var groups = active.Select(project.Resolve).ToLookup(b => b.Parent);
        CheckPhases(project, active, groups);
        var program = new List<Instruction>();
        var axes = new List<DataFiles.AxisPoint>();
        void Emit(string parent, LoopJumps? loop, Instruction? owner)
        {
            foreach (var b in groups[parent])
            {
                var values = CheckParameters(b);
                if (b.Kind == BlockKind.Channel && b.Values == "") throw new InvalidDataException("请先选择记录通道");
                if (ScalarMath.Binary(b.Kind) && (b.Input == "" || b.InputB == null))
                    throw new InvalidDataException($"{b.Title} 请连接输入 A 和输入 B");
                bool jump = b.Kind is BlockKind.Break or BlockKind.Continue;
                if (jump && groups[parent].Last() != b) throw new InvalidDataException("循环跳转必须放在当前分支末尾");
                if (b.Container && !groups.Contains(b.Id)) throw new InvalidDataException($"{b.Title} 缺少子步骤");
                if (jump && loop == null || b.Input == "" && Signals.HasInput(b.Kind) &&
                    b.Kind is not (BlockKind.Supply or BlockKind.Load or BlockKind.Note or BlockKind.Device or BlockKind.Panel))
                    throw new InvalidDataException($"{b.Title} 输入、循环或范围无效");
                if (b.Kind == BlockKind.Probe) ProductModels.Resolve(project.Model, b);
                if (b.Kind == BlockKind.Script)
                {
                    if (b.Input == "" || b.Code.Length is 0 or > 4096 || string.IsNullOrWhiteSpace(b.Unit))
                        throw new InvalidDataException($"{b.Title} 需要标量输入、表达式和输出单位");
                    new Acornima.Parser().ParseScript("(" + b.Code + ")", b.Id, strict: true);
                }
                if (b.Loop)
                {
                    var jumps = new LoopJumps();
                    var headers = new List<Instruction>();
                    for (int point = 0; point < values.Length; point++)
                    {
                        axes.Add(new(b.Id, point, values[point], b.Unit));
                        var header = Add(b, values[point], owner);
                        headers.Add(header);
                        Emit(b.Id, jumps, header);
                        axes.RemoveAt(axes.Count - 1);
                        foreach (var next in jumps.Continues) next.Exit = program.Count;
                        jumps.Continues.Clear();
                    }
                    foreach (var header in headers) header.Exit = program.Count;
                    foreach (var exit in jumps.Breaks) exit.Exit = program.Count;
                }
                else
                {
                    var op = Add(b, b.Value, owner);
                    if (b.Container) Emit(b.Id, loop, op);
                    if (b.Kind == BlockKind.Call) Emit(b.Input, loop, op);
                    if (b.Kind == BlockKind.Break) loop!.Breaks.Add(op);
                    if (b.Kind == BlockKind.Continue) loop!.Continues.Add(op);
                    op.Exit = program.Count;
                }
            }
        }
        Instruction Add(Block b, double value, Instruction? owner)
        {
            if (program.Count >= 1000) throw new InvalidDataException("展开后超过 1000 个节点");
            var instruction = new Instruction(b, value, program.Count) { Axes = [..axes], Parent = owner };
            program.Add(instruction);
            return instruction;
        }
        Emit("", null, null);
        if (project.Libraries != null)
        {
            long records = 0;
            foreach (var instruction in program.Where(i => i.Node.Component != null))
            {
                var call = instruction.Node.Component!;
                foreach (var pin in call.Inputs.Where(p => p.Table != null))
                {
                    var data = project.Tables!.Single(t => t.Key == pin.Table);
                    records += data.Records.Sum(r => (long)r.Count*r.Columns.Length);
                    if (records > 96_000_000) throw new InvalidDataException("展开后每工位最多处理 9600 万个通道数值");
                }
            }
        }
        long SampleCount(Block node) => node.Kind == BlockKind.Capture ? node.Sampling?.Count ?? 64 :
            project.InstrumentSampling(node)?.Count ?? 0;
        if (program.Count(i => project.InstrumentSampling(i.Node)?.Native == true) > 16)
            throw new InvalidDataException("每工位最多读取 16 条原始设备波形，每条最多 100 万点。");
        if (program.Sum(i => SampleCount(i.Node)) > 4_000_000)
            throw new InvalidDataException("每工位的仿真采集展开后不得超过 400 万点");
        if (!program.Any(i => i.Node.Judge || i.Node.Kind is BlockKind.Report or BlockKind.Inspection or BlockKind.Component))
            throw new InvalidDataException("至少添加一项判定或报告数值");
        return [..program];
    }

    private static void CheckPhases(VisualProject project, Block[] active, ILookup<string, Block> groups)
    {
        var resources = project.Devices.ToDictionary(d => d.Id, d => d.Resource);
        foreach (var step in active)
        {
            if (step.Kind == BlockKind.Wait && step.Value >= (project.TimeoutMinutes ?? 10) * 60000)
                throw new InvalidDataException($"{step.Title} 等待时间达到工程运行时限，请调整");
            if (step.Kind == BlockKind.Cleanup)
            {
                if (step.Parent != "" || groups[""].Last().Id != step.Id)
                    throw new InvalidDataException("异常收尾必须放在主序列末尾");
                foreach (var b in groups[step.Id])
                    if (b.Kind == BlockKind.Device
                        ? !project.DeviceRoles!.Single(r => r.Id == b.Device).Driver.Domain.Resolve(b.Action).SafeCleanup
                        : b.Kind is not (BlockKind.Supply or BlockKind.Load or BlockKind.Note or BlockKind.Read) || b.Input != "")
                        throw new InvalidDataException("收尾仅支持独立的模拟电源、负载、读取和常量记录");
            }
            if (step.Kind != BlockKind.Parallel) continue;
            var locals = new HashSet<string>();
            var owners = new Dictionary<string, string>();
            foreach (var branch in groups[step.Id])
            {
                foreach (var action in branch.Kind == BlockKind.Group ? groups[branch.Id] : [branch])
                {
                    if (action.Container || !action.HasOutput || action.Kind is BlockKind.Supply or BlockKind.Load or BlockKind.Component or BlockKind.Device)
                        throw new InvalidDataException("并行分支仅支持独立读取、等待、运算和判定，可用子流程组合");
                    if (locals.Contains(action.Input) || action.InputB != null && locals.Contains(action.InputB))
                        throw new InvalidDataException("并行分支间不能引用对方的结果");
                    if (action.Device != "")
                    {
                        string resource = resources[action.Device];
                        if (!owners.TryAdd(resource, branch.Id) && owners[resource] != branch.Id)
                            throw new InvalidDataException($"并行分支重复使用资源 {resource}");
                    }
                }
                locals.Add(branch.Id);
            }
        }
    }
}

public static class VisualExamples
{
    public static VisualProject LoadSweep() => new("LoadSweep",
    [
        new("supply", BlockKind.Supply, "电源设定", Value: 5.01, Unit: "V"),
        new("amps", BlockKind.Sweep, "负载扫描", Unit: "A", Values: "0, 0.5, 1"),
        new("load", BlockKind.Load, "负载设定", "amps", "amps", Unit: "A"),
        new("meter", BlockKind.Read, "读取电压", "amps", Unit: "V"),
        new("test", BlockKind.Check, "输出电压", "amps", "meter", Low: 4.95, High: 5.05, Unit: "V"),
        new("fail", BlockKind.IfFail, "超限时", "amps", "test"),
        new("verify", BlockKind.ErrorPercent, "偏差复核", "fail", "meter", 5, -1, 1, "%"),
        new("leave", BlockKind.Break, "结束遍历", "fail")
    ]);
}
