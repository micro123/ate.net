using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void ParameterEditor(Panel panel, TextBox? points, TextBox? low, TextBox? high)
    {
        if (points == null && (low == null || high == null)) return;
        var editor = new Panel { Spacing = 4, Visible = false };
        var first = Field(editor, points == null ? "中心值" : "起点", "");
        var second = Field(editor, points == null ? "绝对公差 ±" : "终点", "");
        var count = points == null ? null : Field(editor, "点数（包含起点和终点）", "3");
        var toggle = Row(points == null ? "按公差设置限值" : "生成等间距扫描点", () =>
        {
            editor.Visible = !editor.Visible;
            if (!editor.Visible) return;
            if (points != null)
            {
                string[] values = points.Text.Split([',', '，'], StringSplitOptions.TrimEntries);
                first.Text = values[0];
                second.Text = values[^1];
                count!.Text = Math.Max(2, values.Length).ToString();
            }
            else if (double.TryParse(low!.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double a) &&
                double.TryParse(high!.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double b))
            {
                first.Text = N((a + b) / 2);
                second.Text = ((b - a) / 2).ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
            }
        });
        editor.Add(Key("填入参数", () =>
        {
            try
            {
                double a = Number(first), b = Number(second);
                if (!double.IsFinite(a) || !double.IsFinite(b)) throw new InvalidDataException("请填写有限数值");
                if (points != null)
                {
                    if (!int.TryParse(count!.Text, out int n) || n is < 2 or > 128)
                        throw new InvalidDataException("扫描点数应为 2 至 128 的整数");
                    points.Text = string.Join(", ", Enumerable.Range(0, n).Select(i =>
                        N(i == 0 ? a : i == n - 1 ? b : double.Lerp(a, b, (double)i / (n - 1)))));
                }
                else
                {
                    if (b < 0) throw new InvalidDataException("绝对公差不能为负数");
                    low!.Text = N(a - b);
                    high!.Text = N(a + b);
                }
                editor.Visible = false;
                Status = "已填入参数，请检查后应用";
            }
            catch (FormatException) { Status = "请输入有效数字"; }
            catch (InvalidDataException ex) { Status = ex.Message; }
        }));
        panel.Add(toggle, editor);
    }
}
