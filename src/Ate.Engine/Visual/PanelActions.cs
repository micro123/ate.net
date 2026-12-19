using System.Text.Json.Serialization;

namespace Ate.Visual;

[JsonConverter(typeof(JsonStringEnumConverter<PanelOperation>))]
public enum PanelOperation { Launch, Wait, Enter, Click, Read, Assert, Screenshot }

public sealed record PanelAction(string Target, int Version, PanelOperation Operation, string Control, string Type, int TimeoutMs);
internal sealed record PanelControl(string Id, string Type, string Title, string Unit = "");

internal static class PanelActions
{
    internal const string Application = "ate.simulation.dc-panel";
    internal const string Window = "直流监视器 · 联合仿真";
    private static readonly PanelControl Setpoint = new("setpoint", "TextBox", "设定电压", "V");
    private static readonly PanelControl Apply = new("apply", "Button", "应用设定");
    private static readonly PanelControl Voltage = new("voltage", "TextBlock", "显示电压", "V");
    private static readonly PanelControl Current = new("current", "TextBlock", "显示电流", "A");
    private static readonly PanelControl Display = new("display", "Border", "读数面板");
    private static readonly PanelControl Ready = new("ready", "TextBlock", "已应用");
    internal static PanelControl[] Controls(PanelOperation operation) => operation switch
    {
        PanelOperation.Launch => [],
        PanelOperation.Wait => [Setpoint, Apply, Display, Voltage, Current, Ready],
        PanelOperation.Enter => [Setpoint],
        PanelOperation.Click => [Apply],
        PanelOperation.Read or PanelOperation.Assert => [Voltage, Current],
        PanelOperation.Screenshot => [Display, Voltage, Current],
        _ => throw new InvalidDataException("未知面板操作。")
    };

    internal static string Title(PanelOperation operation) => operation switch
    {
        PanelOperation.Launch => "启动直流监视器",
        PanelOperation.Wait => "等待控件可见",
        PanelOperation.Enter => "输入设定值",
        PanelOperation.Click => "点击控件",
        PanelOperation.Read => "读取显示值",
        PanelOperation.Assert => "断言显示范围",
        PanelOperation.Screenshot => "截取控件图像",
        _ => throw new InvalidDataException("未知面板操作。")
    };

    internal static Block Make(string id, PanelOperation operation, string? control = null)
    {
        var choices = Controls(operation);
        var selected = control == null ? choices.FirstOrDefault() : choices.Single(c => c.Id == control);
        return new Block(id, BlockKind.Panel, Title(operation), Unit: Unit(operation, selected),
            Value: operation == PanelOperation.Enter ? 5 : 0, High: operation == PanelOperation.Assert ? 30 : 0)
        {
            Panel = new(Application, 1, operation, selected?.Id ?? "", selected?.Type ?? "",
                operation == PanelOperation.Launch ? 10000 : 3000)
        };
    }

    private static string Unit(PanelOperation operation, PanelControl? control) =>
        operation is PanelOperation.Read or PanelOperation.Assert or PanelOperation.Enter ? control!.Unit : "";

    internal static Block WithControl(Block block, PanelControl control)
    {
        var action = block.Panel!;
        if (!Controls(action.Operation).Contains(control))
            throw new InvalidDataException("所选控件不支持当前操作。");
        return block with
        {
            Panel = action with { Control = control.Id, Type = control.Type },
            Unit = Unit(action.Operation, control)
        };
    }

    internal static PanelControl? Resolve(PanelAction action)
    {
        if (action.Target != Application || action.Version != 1 || action.TimeoutMs is < 100 or > 30000)
            throw new InvalidDataException("仅支持本机直流监视器第 1 版，单步时限为 100 至 30000 ms。");
        if (action.Operation == PanelOperation.Launch && action.Control == "" && action.Type == "") return null;
        return Controls(action.Operation).SingleOrDefault(c => action.Control == c.Id && action.Type == c.Type)
            ?? throw new InvalidDataException("控件标识、类型与面板操作不匹配。");
    }

    internal static void Shape(Block b)
    {
        if (b.Kind != BlockKind.Panel)
        {
            if (b.Panel != null) throw new InvalidDataException("仅界面步骤可指定面板操作。");
            return;
        }
        var a = b.Panel ?? throw new InvalidDataException("界面步骤缺少面板操作。");
        if (b.Parent != "" || b.Device != "" || b.Unit != Unit(a.Operation, Resolve(a)) ||
            b.InputB != null || b.Values != "" || b.Code != "" ||
            a.Operation != PanelOperation.Enter && (b.Input != "" || b.Value != 0) ||
            a.Operation != PanelOperation.Assert && (b.Low != 0 || b.High != 0 || b.Spec != ""))
            throw new InvalidDataException($"{b.Title} 须在主序列中使用匹配的参数和单位。");
        if (a.Operation == PanelOperation.Enter) CheckInput(b.Value);
    }

    internal static void CheckInput(double voltage)
    {
        if (!double.IsFinite(voltage) || voltage is < 0 or > 30 || Math.Round(voltage, 6) != voltage)
            throw new InvalidDataException("面板电压限 0 至 30 V，最多 6 位小数。");
    }

    internal static void CheckSequence(VisualProject project, Block[] active)
    {
        if (!project.HasPanel) return;
        var panels = active.Where(b => b.Panel != null).ToArray();
        if (panels.FirstOrDefault()?.Panel?.Operation != PanelOperation.Launch ||
            panels.Count(b => b.Panel!.Operation == PanelOperation.Launch) != 1)
            throw new InvalidDataException("联合仿真必须且只能启动一次面板，并放在所有界面操作之前。");
        if (project.HasInspectionPlan || project.DeviceRoles == null || !active.Any(b => b.Kind == BlockKind.Device))
            throw new InvalidDataException("联合仿真需要启用设备步骤，不能与检测方案组合。");
        if (panels.Count(b => b.Panel!.Operation == PanelOperation.Screenshot) > 16)
            throw new InvalidDataException("一次联合仿真最多截取 16 张控件图像。");
    }
}
