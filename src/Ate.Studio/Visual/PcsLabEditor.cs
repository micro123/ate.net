using System.Globalization;
using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private PcsInstrument? _pcsInstrument;

    private static DateOnly ReadDate(TextBox box) =>
        DateOnly.TryParseExact(box.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        ? d : throw new InvalidDataException("日期格式应为 yyyy-MM-dd");

    private static double? OptionalNumber(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : Number(box);
    private static string OptionalValue(double? v) => v is { } a ? N(a) : "";

    private void PcsConditions(PcsPlan plan, Panel list, Panel props)
    {
        var session = plan.Session;
        list.Add(PcsTitle("试验条件"), Hint("填写检测当天的记录。环境专项按对应方法另行核实。"));
        TextBox Box(string value) => new() { Text = value, Height = 32 };
        var date = Box(session.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
        var site = Box(session.Site);
        var inspector = Box(session.Inspector);
        var model = Box(session.Model);
        var serial = Box(session.Serial);
        var specification = Box(session.Specification);
        var procedure = Box(session.Procedure);
        var safety = Box(session.SafetyPlan);
        var electrical = Box(session.Electrical);
        var grid = PcsChoice(["模拟电网或独立试验","直接接入公共电网"], session.PublicGrid ? "直接接入公共电网" : "");
        var temp = Box(OptionalValue(session.TemperatureC));
        var humidity = Box(OptionalValue(session.HumidityPercent));
        var pressure = Box(OptionalValue(session.PressureKpa));
        const string cols = "92,*,92,*";
        list.Add(Section("受试设备与人员"),
            PcsLine(cols, PcsCell("型号"), model, PcsCell("序列号"), serial),
            PcsLine(cols, PcsCell("试验日期"), date, PcsCell("检查人"), inspector),
            PcsLine(cols, PcsCell("试验场地"), site, PcsCell("技术资料"), specification),
            PcsLine(cols, PcsCell("检测方案"), procedure, PcsCell("安全文件"), safety),
            Section("环境记录    ·    5.1"),
            PcsLine(cols, PcsCell("温度 °C"), temp, PcsCell("湿度 %"), humidity),
            PcsLine(cols, PcsCell("气压 kPa"), pressure, PcsCell("日期格式"), PcsCell("yyyy-MM-dd")),
            Section("电气条件    ·    5.2"),
            PcsLine(cols, PcsCell("电网接入"), grid, PcsCell("报告编号"), electrical),
            Hint("直接接入时核对谐波、间谐波、电压偏差、波动与闪变、三相不平衡度和频率偏差。"),
            Key("保存试验条件", () => Guard(() =>
            {
                var next = new PcsSession
                {
                    Date = string.IsNullOrWhiteSpace(date.Text) ? null : ReadDate(date), Site = site.Text.Trim(),
                    Inspector = inspector.Text.Trim(), Model = model.Text.Trim(), Serial = serial.Text.Trim(),
                    Specification = specification.Text.Trim(), Procedure = procedure.Text.Trim(), SafetyPlan = safety.Text.Trim(),
                    PublicGrid = grid.SelectedIndex == 1, Electrical = electrical.Text.Trim(),
                    TemperatureC = OptionalNumber(temp), HumidityPercent = OptionalNumber(humidity), PressureKpa = OptionalNumber(pressure)
                };
                Edit(Project with { Pcs = plan with { Session = next } });
            })));
        var numbers = Project.Blocks.Where(b => b.Kind == BlockKind.Inspection && !b.Disabled).Select(b => PcsCatalog.Resolve(b).Number);
        var issues = plan.LabIssues(numbers).ToArray();
        props.Add(Section($"记录核对    {issues.Length} 项待补充"), Row("编辑仪器清单", () => Guard(() => ShowPcs("仪器清单"))));
        foreach (string issue in issues) props.Add(Hint(issue));
        if (issues.Length == 0) props.Add(Hint("已填字段满足基本核查条件，设备资质与实际试验仍需复核。"));
    }

    private void PcsInstruments(PcsPlan plan, Panel list, Panel props)
    {
        var current = plan.Instruments.FirstOrDefault(i => ReferenceEquals(i, _pcsInstrument));
        var capabilities = new Border();
        Func<Dictionary<string,double>?> read = () => null;
        list.Add(PcsTitle("检测仪器与校准"), Hint($"检测日期    {plan.Session.Date?.ToString("yyyy-MM-dd") ?? "未填写"}    按检测日核对校准有效期。"),
            capabilities,
            Row("＋  登记仪器", () => Guard(() => { _pcsInstrument = null; ShowPcs("仪器清单"); })));
        const string cols = "1.2*,1.4*,*,1.25*,1.2*,.8*";
        list.Add(PcsBand(SpecLine(cols, ["编号", "类型", "型号", "证书编号", "有效期至", "核对"])));
        foreach (var instrument in plan.Instruments)
        {
            var issues = plan.InstrumentIssues(instrument).ToArray();
            var button = Row(instrument.Serial, () => Guard(() => { _pcsInstrument = instrument; Refresh(); }), instrument == current);
            button.ToolTipText = instrument.Serial;
            list.Add(PcsLine(cols, button, PcsCell(instrument.Role), PcsCell(instrument.Model), PcsCell(instrument.Certificate),
                PcsCell(instrument.Expires.ToString("yyyy-MM-dd")), PcsCell(issues.Length > 0 ? "复核" : "有效", issues.Length > 0 ? 0x995100u : 0x006D51u)));
            foreach (string issue in issues) list.Add(Hint(issue));
        }
        list.Add(Hint("按 §6.1 核对传感器响应及带宽、采集装置采样率及频率误差。外部试验与专用设备的资质需查阅证明文件。"));
        var type = Options(props, "仪器类型", PcsInstrument.Roles, current?.Role ?? PcsInstrument.Roles[0]);
        var model = Field(props, "型号", current?.Model ?? "");
        var serial = Field(props, "仪器编号", current?.Serial ?? "");
        var certificate = Field(props, "检定 / 校准证书", current?.Certificate ?? "");
        var begin = Field(props, "校准日期 (yyyy-MM-dd)", current?.Calibrated.ToString("yyyy-MM-dd") ?? "");
        var end = Field(props, "有效期至 (yyyy-MM-dd)", current?.Expires.ToString("yyyy-MM-dd") ?? "");
        var caption = Section("");
        var precision = new TextBox { Text = OptionalValue(current?.Accuracy), Height = 32 };
        props.Add(caption, precision);
        var sensor = new Panel { Spacing = 4 };
        var response = Field(sensor, "响应时间 (µs)", OptionalValue(current?.ResponseUs));
        var bandwidth = Field(sensor, "带宽 (kHz)", OptionalValue(current?.BandwidthKhz));
        var daq = new Panel { Spacing = 4 };
        var sample = Field(daq, "采样率 (kHz)", OptionalValue(current?.SampleKhz));
        var error = Field(daq, "频率误差 (Hz)", OptionalValue(current?.FrequencyErrorHz));
        void Update()
        {
            var role = (string)type.SelectedItem!;
            caption.Text = $"精度 ({PcsInstrument.AccuracyUnit(role)})";
            sensor.Visible = role is "电压传感器" or "电流传感器";
            daq.Visible = role == "数据采集装置";
            read = CapabilityEditor(plan,role,current,capabilities);
        }
        type.SelectionChanged += (_, _) => Update();
        Update();
        void Save(PcsInstrument? next)
        {
            var instruments = plan.Instruments.ToList();
            if (current == null) instruments.Add(next!);
            else if (next == null) instruments.Remove(current);
            else instruments[instruments.IndexOf(current)] = next;
            _pcsInstrument = null;
            Edit(Project with { Pcs = plan with { Instruments = instruments.ToArray() } });
        }
        props.Add(sensor, daq, Key(current == null ? "添加仪器记录" : "更新仪器记录", () => Guard(() =>
            Save(new((string)type.SelectedItem!, model.Text.Trim(), serial.Text.Trim(), certificate.Text.Trim(),
                ReadDate(begin), ReadDate(end), OptionalNumber(precision),
                sensor.Visible ? OptionalNumber(response) : null, sensor.Visible ? OptionalNumber(bandwidth) : null,
                daq.Visible ? OptionalNumber(sample) : null, daq.Visible ? OptionalNumber(error) : null)
                { Capabilities = read() }))));
        if (current != null) props.Add(Row("移除仪器记录", () => Guard(() => Save(null))));
    }
}
