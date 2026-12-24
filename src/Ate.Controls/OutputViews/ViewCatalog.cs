using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Controls;

// The wire contract is checked by headless publishers too. Only the GUI creates controls.
public static class ViewCatalog
{
    public static IReadOnlyList<ViewDescriptor> Choices(OutputType type) => ViewContract.Choices(type);
    public static ViewDescriptor Match(OutputType type, string? view = null, int version = 1) =>
        ViewContract.Match(type, view, version);
    public static void CheckPublicTypes(OutputType type) => ViewContract.CheckPublicTypes(type);

    public static OutputView Create(ViewContent content)
    {
        var control = new OutputView();
        control.Show(content);
        return control;
    }
}

public static class OutputText
{
    public static string Verdict(TestVerdict verdict) => verdict switch
    {
        TestVerdict.Pass => "合格", TestVerdict.Fail => "超限",
        TestVerdict.Indeterminate => "待复核", _ => "仅记录"
    };

    public static string Number(double n, int? decimals = null)
    {
        string text = n.ToString(decimals == null ? "G8" : $"F{Math.Clamp(decimals.Value, 0, 12)}",
            System.Globalization.CultureInfo.InvariantCulture);
        return text == "-0" || text.StartsWith("-0.",StringComparison.Ordinal) && text.AsSpan(3).IndexOfAnyExcept('0') < 0
            ? text[1..] : text;
    }

    internal static string Quantity(double value, string unit, int? decimals) =>
        decimals == null ? EngineeringText.Format(value, unit, 8) : (Number(value, decimals) + " " + unit).TrimEnd();

    public static string Format(OutputCell cell, int? decimals = null, bool unit = true)
    {
        var t = cell.Type;
        if (cell.Value == null) return cell.Reason.Length > 0 ? cell.Reason : "未提供";
        if (!cell.HasValue) return cell.Reason.Length > 0 ? "—  " + cell.Reason : "—";
        var value = cell.Value;
        var fields = value.Fields;
        string Numeric(double n) => unit ? Quantity(n, t.Unit, decimals) : Number(n, decimals);
        return t.Kind switch
        {
            OutputKind.Number or OutputKind.Duration => Numeric(value.Number),
            OutputKind.Measurement => fields["value"].Kind == TestValueKind.Null ? "—" : Numeric(fields["value"].Number),
            OutputKind.Boolean => value.Boolean ? "是" : "否",
            OutputKind.Verdict => Verdict(Enum.Parse<TestVerdict>(value.Text!)),
            OutputKind.Progress => fields["total"].Kind == TestValueKind.Null ? $"已完成 {fields["done"].Number}" :
                $"{fields["done"].Number} / {fields["total"].Number}",
            OutputKind.Record => $"{t.VisibleFields.Count()} 个字段",
            OutputKind.Table or OutputKind.List => value.Items.Count == 0 ? "暂无记录" : $"{value.Items.Count} 行",
            OutputKind.Series or OutputKind.Channel => "查看通道" + (t.Unit == "" ? "" : " · " + t.Unit),
            OutputKind.Evidence => $"{fields["name"].Text}  {fields["type"].Text}  {fields["integrity"].Text}",
            _ => value.Text == "" ? "空文本" : value.Text!
        };
    }
}
