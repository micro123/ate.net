using System.Globalization;

namespace Ate.Visual;

public static partial class VisualRun
{
    private sealed record Instruction(Block Node, double Argument, int Index)
    {
        public int Exit { get; set; }
    }

    // Expand finite sweeps at publish time. A branch only jumps forward within its enclosing list.
    private static Instruction[] Compile(VisualProject project)
    {
        project.Validate();
        foreach (var d in project.Devices) SimDriver.CheckPort(d, true);
        var blocks = project.Blocks.ToDictionary(b => b.Id);
        var groups = project.Blocks.Select(project.Resolve).ToLookup(b => b.Parent);
        var program = new List<Instruction>();
        void Emit(string parent, int? loop)
        {
            foreach (var b in groups[parent])
            {
                if (b.Kind == BlockKind.Break && groups[parent].Last() != b) throw new InvalidDataException("跳出循环必须放在当前分支末尾");
                if (b.Container && !groups.Contains(b.Id)) throw new InvalidDataException($"{b.Title} 缺少子步骤");
                if (b.Kind is BlockKind.IfFail or BlockKind.IfPass && (b.Input == "" || !blocks[b.Input].Judge) ||
                    b.Kind == BlockKind.Break && loop == null || b.Judge && b.Low > b.High ||
                    b.Kind is BlockKind.Check or BlockKind.ErrorPercent && b.Input == "" ||
                    b.Kind == BlockKind.ErrorPercent && b.Value == 0 ||
                    b.Kind == BlockKind.Wait && (b.Input != "" || b.Value is < 0 or > 30000) ||
                    b.Kind is BlockKind.Read or BlockKind.Retest && b.Input != "")
                    throw new InvalidDataException($"{b.Title} 输入、循环或范围无效");
                if (b.Input != "" && (blocks[b.Input].Kind is BlockKind.Group or BlockKind.IfFail or BlockKind.IfPass or BlockKind.Break ||
                    blocks[b.Input].Kind == BlockKind.Sweep && !Inside(b, b.Input)))
                    throw new InvalidDataException($"{b.Title} 引用了不可用的输出");
                Signals.Check(b, blocks.GetValueOrDefault(b.Input), true);
                if (b.Kind == BlockKind.Probe) ProductModels.Resolve(project.Model, b);
                if (b.Kind == BlockKind.Script)
                {
                    if (b.Input == "" || b.Code.Length is 0 or > 4096 || string.IsNullOrWhiteSpace(b.Unit))
                        throw new InvalidDataException($"{b.Title} 需要标量输入、表达式和输出单位");
                    new Acornima.Parser().ParseScript("(" + b.Code + ")", b.Id, strict: true);
                }
                if (b.Kind == BlockKind.Sweep)
                {
                    int start = program.Count;
                    var points = b.Values.Split([',','，'], StringSplitOptions.TrimEntries);
                    if (points.Length > 128) throw new InvalidDataException("单次遍历最多 128 点");
                    foreach (var text in points)
                    {
                        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double point) || !double.IsFinite(point))
                            throw new InvalidDataException($"{b.Title} 遍历值无效");
                        Add(b, point);
                        Emit(b.Id, start);
                    }
                    program[start].Exit = program.Count;
                }
                else
                {
                    var op = Add(b, b.Value);
                    if (b.Container) Emit(b.Id, loop);
                    op.Exit = b.Kind == BlockKind.Break ? loop!.Value : program.Count;
                }
            }
        }
        bool Inside(Block b, string id)
        {
            while (b.Parent != "") { if (b.Parent == id) return true; b = blocks[b.Parent]; }
            return false;
        }
        Instruction Add(Block b, double value)
        {
            if (program.Count >= 1000) throw new InvalidDataException("展开后超过 1000 个节点");
            var instruction = new Instruction(b, value, program.Count);
            program.Add(instruction);
            return instruction;
        }
        Emit("", null);
        foreach (var op in program.Where(o => o.Node.Kind == BlockKind.Break)) op.Exit = program[op.Exit].Exit;
        if (!program.Any(i => i.Node.Judge)) throw new InvalidDataException("至少需要一项判定");
        return [..program];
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
