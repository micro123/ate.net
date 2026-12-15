using System.Globalization;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    private MeasurementLimit[] _limits = [];
    private int _resistance = 100;
    private readonly Dictionary<string, MeasurementLimit> _working = [];
    private Metric _metric = Metric.All[0];
    private string _low = "", _high = "", _ohms = "";
    private enum Field { Low, High, Resistance }
    private Field _field;
    private bool _replace;
    [Observable] private bool _limitsOpen;
    [Observable] private string _metricTitle = "";
    [Observable] private string _metricStatus = "";
    [Observable] private string _limitComparison = "";
    [Observable] private string _loadPreview = "";
    [Observable] private string _lowerKey = "";
    [Observable] private string _upperKey = "";
    [Observable] private string _ohmKey = "";
    [Observable] private string _toggleLabel = "";
    [Observable] private string _spanRange = "";
    [Observable] private string _meanRange = "";
    [Observable] private string _minRange = "";
    [Observable] private string _maxRange = "";
    [Observable] private string _currentRange = "";
    [Observable] private string _powerRange = "";

    [Command] private void EditLimits()
    {
        if (!Engineer || !EngineeringOpen || Busy) return;
        HideKeyboard?.Invoke();
        _working.Clear();
        foreach (var limit in _limits) _working.Add(limit.Id, limit);
        _ohms = _resistance.ToString(CultureInfo.InvariantCulture);
        LimitsOpen = true;
        SelectMetric(Metric.All[0]);
    }

    private void SelectMetric(Metric metric)
    {
        _metric = metric;
        var range = _working.GetValueOrDefault(metric.Id) ?? metric.Default;
        _low = range.Low.ToString(CultureInfo.InvariantCulture);
        _high = range.High.ToString(CultureInfo.InvariantCulture);
        SelectField(Field.Low);
    }

    private void SelectField(Field field)
    {
        _field = field;
        _replace = true;
        MetricStatus = field == Field.Resistance ? "共用阻值  1 至 10000 Ω，整数" : "上下限均含边界，最多三位小数";
        RefreshLimits();
    }

    private void RefreshLimits()
    {
        string Range(Metric m)
        {
            string range = _working.TryGetValue(m.Id, out var r) ? $"{r.Low:G} ~ {r.High:G} {m.Unit}" : "关闭";
            return $"{(m == _metric ? "▶ " : "")}{m.Label}     {range}";
        }
        SpanRange = Range(Metric.All[0]);
        MeanRange = Range(Metric.All[1]);
        MinRange = Range(Metric.All[2]);
        MaxRange = Range(Metric.All[3]);
        CurrentRange = Range(Metric.All[4]);
        PowerRange = Range(Metric.All[5]);
        MetricTitle = $"{_metric.Label}   /   {_metric.Unit}";
        LimitComparison = CompareLimits(_catalogState.Latest(_product).Program, _working.Values, _ohms);
        LoadPreview = "请输入有效阻值";
        if (int.TryParse(_ohms, out int resistance) && resistance is >= 1 and <= 10000)
        {
            string Estimate(double peak)
            {
                double rms = peak / Math.Sqrt(2);
                return $"{rms:F4} V      {1000 * rms / resistance:F3} mA      {1000 * rms * rms / resistance:F3} mW";
            }
            LoadPreview = $"标称阻值    {resistance} Ω\n\nA / B / C    峰值 3.3 V\n{Estimate(3.3)}\n\nD    峰值 4.1 V\n{Estimate(4.1)}";
        }
        ToggleLabel = _working.ContainsKey(_metric.Id) ? "已启用" : "已关闭";
        LowerKey = (_field == Field.Low ? "▶ " : "") + "下限  " + _low;
        UpperKey = (_field == Field.High ? "▶ " : "") + "上限  " + _high;
        OhmKey = (_field == Field.Resistance ? "▶ " : "") + "Ω  " + _ohms;
    }

    private bool SaveMetric()
    {
        static bool Parse(string text, out decimal number) =>
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out number) && number is >= -100000 and <= 100000 && decimal.Round(number, 3) == number;
        if (_working.ContainsKey(_metric.Id))
        {
            if (!Parse(_low, out var low) || !Parse(_high, out var high) || low > high)
            {
                MetricStatus = "检查上下限顺序、数值及小数位";
                return false;
            }
            _working[_metric.Id] = new(_metric.Id, low, high);
        }
        return true;
    }

    private void Pick(int index) { if (SaveMetric()) SelectMetric(Metric.All[index]); }
    [Command] private void PickSpan() => Pick(0);
    [Command] private void PickMean() => Pick(1);
    [Command] private void PickMin() => Pick(2);
    [Command] private void PickMax() => Pick(3);
    [Command] private void PickCurrent() => Pick(4);
    [Command] private void PickPower() => Pick(5);
    [Command] private void EditLow() => SelectField(Field.Low);
    [Command] private void EditHigh() => SelectField(Field.High);
    [Command] private void EditResistance() => SelectField(Field.Resistance);
    [Command] private void ToggleMetric()
    {
        if (!_working.Remove(_metric.Id)) _working.Add(_metric.Id, _metric.Default);
        SelectMetric(_metric);
    }
    [Command] private void AllMetrics()
    {
        if (!SaveMetric()) return;
        foreach (var metric in Metric.All) _working.TryAdd(metric.Id, metric.Default);
        SelectMetric(_metric);
    }
    [Command] private void DiscardLimits() => LimitsOpen = false;
    [Command] private void AcceptLimits()
    {
        if (!SaveMetric()) return;
        if (!int.TryParse(_ohms, NumberStyles.None, CultureInfo.InvariantCulture, out var ohms) || ohms is < 1 or > 10000)
        {
            MetricStatus = "阻值应为 1 至 10000 Ω 的整数";
            return;
        }
        _limits = Metric.All.Where(m => _working.ContainsKey(m.Id)).Select(m => _working[m.Id]).ToArray();
        _resistance = _limits.Any(l => l.Id is "current" or "power") ? ohms : 100;
        LimitsOpen = false;
        DescribeChange();
        EngineeringStatus = $"草稿含 RMS 和 {_limits.Length} 项附加判定，发布后生效。";
    }

    private void EnterDigit(string key)
    {
        string text = _field switch { Field.Low => _low, Field.High => _high, _ => _ohms };
        if (_field == Field.Resistance && key is "." or "-") return;
        if (key == "clear") text = "";
        else if (key == "back") text = text.Length == 0 ? "" : text[..^1];
        else if (key == "-") text = _replace ? "-" : text.StartsWith('-') ? text[1..] : "-" + text;
        else
        {
            if (_replace) text = "";
            if (key == "." && text.Contains('.')) return;
            if (text.Length >= 11) return;
            text += key;
        }
        _replace = false;
        if (_field == Field.Resistance) _ohms = text;
        else
        {
            _working.TryAdd(_metric.Id, _metric.Default);
            if (_field == Field.Low) _low = text; else _high = text;
            if (SaveMetric()) MetricStatus = "已启用当前项，确认后写入草稿";
        }
        RefreshLimits();
    }
    [Command] private void Zero() => EnterDigit("0");
    [Command] private void One() => EnterDigit("1");
    [Command] private void Two() => EnterDigit("2");
    [Command] private void Three() => EnterDigit("3");
    [Command] private void Four() => EnterDigit("4");
    [Command] private void Five() => EnterDigit("5");
    [Command] private void Six() => EnterDigit("6");
    [Command] private void Seven() => EnterDigit("7");
    [Command] private void Eight() => EnterDigit("8");
    [Command] private void Nine() => EnterDigit("9");
    [Command] private void Dot() => EnterDigit(".");
    [Command] private void Sign() => EnterDigit("-");
    [Command] private void Erase() => EnterDigit("back");
    [Command] private void ClearField() => EnterDigit("clear");
}
