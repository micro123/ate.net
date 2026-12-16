using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string?,string?>? ChooseRecording;
    private sealed record CsvDraft(PcsCase Case, string File, string[] Header);
    private CsvDraft? _csvDraft;

    private static ComboBox PcsChoice(string[] items, string initial) => new()
    {
        Items = items, SelectedIndex = Math.Max(0, Array.IndexOf(items, initial)), Height = 32
    };

    private void PcsRecording(PcsPlan plan, PcsCase c, Panel tools, Panel list, Panel props)
    {
        void Export(bool template)
        {
            var path = ChooseRecording?.Invoke(c.Id + (template ? "-template.csv" : ".csv"));
            if (path == null) return;
            PcsCsv.Export(path, c, template, plan);
            Status = "已导出 " + Path.GetFileName(path);
        }
        var keys = plan.RequiredChannels(c);
        list.Add(Hint(c.Item == 36 ? $"{c.Id}    前、右、后、左，用 0、1、2、3 表示位置"
            : c.Ordinal ? $"{c.Id}    频谱 {c.Count} 行    由 0 开始按序号录入"
            : $"{c.Id}    {c.Count} 点   ·   周期 {N(c.PeriodMs)} ms    ·   时长 {N(c.DurationMs / 1000)} s"));
        if (keys.Length > 0) tools.Add(Row("导出 CSV 表头", () => Guard(() => Export(true))));
        if (c.Capture is { } cap)
        {
            var series = cap.Unpack(c);
            var names = series.Columns.Keys.ToArray();
            var channel = Options(props, "预览通道", names, c.Item == 20 ? "Iharm" : c.Item == 57 ? "InterV" : names[0]);
            var scope = new WaveformView { Height = 225 };
            var ranges = Hint("");
            void Update()
            {
                string key = names[channel.SelectedIndex];
                string unit = PcsCapture.Channels[key];
                var values = series.Channel(key);
                scope.Data = new([new ChartSeries("samples", key, new SampledData(values, 0, c.PeriodMs), unit)],
                    c.Ordinal ? "序号" : "ms");
                scope.ActiveSeriesId = "samples";
                scope.FitChannel("samples");
                ranges.Text = $"{key} ({unit})    最小 {values.Min():G7}    均值 {PcsSeries.Mean(values):G7}    最大 {values.Max():G7}";
            }
            channel.SelectionChanged += (_, _) => Update();
            Update();
            if (c.Count > 1) list.Add(scope);
            list.Add(ranges);
            const string cols = "1.5*,1.4*,*,*,*,*";
            list.Add(PcsBand(SpecLine(cols, ["原始列", "工程通道", "原单位", "目标", "比例", "偏置"])));
            foreach (var m in cap.Mapping)
                list.Add(SpecLine(cols, [m.Source, m.Channel, m.Unit, PcsCapture.Channels[m.Channel], N(m.Scale), N(m.Offset)]));
            list.Add(Section("原始记录 SHA-256"), PcsCell(cap.SourceHash));
            if (cap.Timing is { } times)
            {
                list.Add(Hint($"{times.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}   ·   {c.Input!.Protocol}   ·   最大时基偏差 {N(times.MaxErrorMs)} ms"),
                    Section("点表 SHA-256"), PcsCell(times.Recipe));
                props.Add(Row("导出原始时刻 CSV", () => Guard(() =>
                {
                    if (ChooseRecording?.Invoke(c.Id + "-times.csv") is { } path) PcsCsv.ExportTimes(path,c);
                })));
            }
            props.Add(Section(cap.Source), Hint($"{cap.Clock}    {cap.TimeColumn} ({cap.TimeUnit})"),
                Hint(c.Ordinal ? "序号代表测点位置。导出保留工程单位。" : $"原始起点 {N(cap.StartMs)} ms。图表与导出均使用相对时间和换算后的单位。"),
                Row("导出归一化 CSV", () => Guard(() => Export(false))),
                Row("移除当前记录", () => Guard(() => { _csvDraft = null; SetCase(plan, c, c with { Capture = null }); })));
            return;
        }

        props.Add(Key("选择 CSV 文件", () => Guard(() =>
        {
            var path = ChooseRecording?.Invoke(null);
            if (path == null) return;
            _csvDraft = new(c, path, PcsCsv.Columns(path));
            Refresh();
        })));
        if (keys.Length > 0) list.Add(Hint("预设通道    " + string.Join("    ", keys.Select(k => $"{k} ({PcsCapture.Channels[k]})"))));
        if (_csvDraft is not { } draft || !ReferenceEquals(c, draft.Case))
        {
            list.Add(Hint("选择同一时钟的 UTF-8 CSV。首行列名，后续每行一个采样时刻，不允许遗漏、重复或额外样点。"),
                Hint("选好文件后可指定时间列，映射通道，调整单位、比例及偏置。已有同名通道会自动选中。"));
            return;
        }
        var headers = draft.Header;
        var time = Options(props, c.Ordinal ? "序号列" : "时间列", headers, c.Ordinal ? "index" : "time_ms");
        var unitSelector = Options(props, "横轴单位", c.Ordinal ? ["序号"] : ["ms", "µs", "s"], "ms");
        var clock = Field(props, "时钟标识", "CSV 同步记录");
        list.Add(Section(Path.GetFileName(draft.File)), Hint("换算到目标单位后乘比例，再加偏置。时间列请选择“忽略”。"));
        string[] targets = ["忽略", ..keys, ..PcsCapture.Channels.Keys.Except(keys)];
        const string fields = "1.5*,1.4*,*,*,*,*";
        list.Add(PcsBand(SpecLine(fields, ["CSV 列", "工程通道", "原单位", "目标", "比例", "偏置"])));
        var map = new List<Func<PcsMapping?>>();
        foreach (string name in headers)
        {
            var target = PcsChoice(targets, targets.FirstOrDefault(t => t.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? "忽略");
            var source = PcsChoice(["—"], "—");
            var unit = PcsCell("");
            var scale = new TextBox { Text = "1", Height = 32 };
            var offset = new TextBox { Text = "0", Height = 32 };
            void Change()
            {
                string key = targets[target.SelectedIndex];
                string normalized = PcsCapture.Channels.GetValueOrDefault(key, "—");
                string[] choices = [normalized, ..ScalarMath.Units.Where(u => u != normalized && ScalarMath.Factor(u, normalized) != null)];
                source.Items = choices;
                source.SelectedIndex = 0;
                unit.Text = unit.ToolTipText = normalized;
                scale.IsEnabled = offset.IsEnabled = source.IsEnabled = target.SelectedIndex != 0;
            }
            target.SelectionChanged += (_, _) => Change();
            Change();
            list.Add(PcsLine(fields, PcsCell(name), target, source, unit, scale, offset));
            map.Add(() => target.SelectedIndex == 0 ? null :
                new(name, targets[target.SelectedIndex], (string)source.SelectedItem!, Number(scale), Number(offset)));
        }

        props.Add(Key("校验并导入", () => Guard(() =>
        {
            var channels = map.Select(f => f()).OfType<PcsMapping>().ToArray();
            string t = headers[time.SelectedIndex], u = (string)unitSelector.SelectedItem!, id = clock.Text.Trim();
            AcquireRecord(plan, c, token => PcsCsv.Import(plan, c, draft.File, t, u, id, channels, token));
        })), Hint("导入成功后会随工程保存记录。再次导入需移除原记录，可撤销。"));
    }

    private void AcquireRecord(PcsPlan plan, PcsCase c, Func<CancellationToken,PcsCapture> read)
        => AcquireRecord(plan, c, token => Task.FromResult(read(token)));

    private void AcquireRecord(PcsPlan plan, PcsCase c, Func<CancellationToken,Task<PcsCapture>> read)
    {
        if (c.Capture != null) throw new InvalidDataException("请先移除原记录");
        var token = (_stop = new()).Token;
        Status = $"正在读取 {c.Id}，可点击停止";
        Transport();
        Shell.Find<Button>("Pause").IsEnabled = false;
        Pending = Task.Run(async () =>
        {
            PcsCapture? capture = null;
            string? error = null;
            try { capture = await read(token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error = ex.Message; }
            _dispatcher.TryPost(() =>
            {
                _stop?.Dispose();
                _stop = null;
                Transport();
                Guard(() =>
                {
                    if (token.IsCancellationRequested) { Status = "已取消采集"; return; }
                    if (error != null || capture == null) throw new InvalidDataException(error ?? "未取得采集记录");
                    _csvDraft = null;
                    SetCase(plan, c, c with { Capture = capture });
                    Status = $"{c.Id} · {capture.Source} · 已记录 {c.Count} 组数据";
                    Log.Write("记录", Status);
                });
            });
        });
    }
}
