using System.Globalization;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Observable] private string _benchProduct = "";
    [Observable] private string _benchNominal = "";
    [Observable] private string _benchResistance = "";
    [Observable] private string _benchFault = "";
    [Observable] private string _benchUnseated = "";
    [Observable] private string _benchNotice = "";
    [Observable] private bool _benchEditable;

    [Command] private void ShowBenchSetup() => DockRequested?.Invoke("@setup");

    [Command] private void ResetBenchSetup()
    {
        var plan = Bench?.Plan;
        BenchEditable = plan != null;
        BenchProduct = plan?.Product ?? "";
        BenchNominal = plan == null ? "" : Invariant(plan.Nominal);
        BenchResistance = plan == null ? "" : Invariant(plan.Resistance);
        BenchFault = plan?.FaultStation ?? "";
        BenchUnseated = plan?.UnseatedStation ?? "";
        BenchNotice = plan == null
            ? Bench?.Source == null ? "单仪表工程使用内置台架。可新建多仪器工程。" : Bench.Note
            : $"{plan.Routes.Length} 个仪器    ·    {plan.Library.Length} 个测试项    ·    {plan.Sequence.Length} 步";
    }

    [Command] private void ApplyBenchSetup() => StudioAction(() =>
    {
        if (Bench?.Plan == null || Bench.Source != _scripts!.Lab || ManualConnected) return;
        try
        {
            static double ReadNumber(string value, string label) =>
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)
                    ? n : throw new InvalidDataException($"请为{label}填写有效数值。");
            var plan = Bench.Plan with
            {
                Product = BenchProduct.Trim(),
                Nominal = ReadNumber(BenchNominal, "标称电压"),
                Resistance = ReadNumber(BenchResistance, "内阻"),
                FaultStation = BenchFault.Trim(),
                UnseatedStation = BenchUnseated.Trim()
            };
            ApplyLabDraft(plan, "台架配置已应用到工程草稿。");
            BenchNotice = ScriptStatus;
        }
        catch (InvalidDataException ex) { BenchNotice = ScriptStatus = ex.Message; }
    });
}
