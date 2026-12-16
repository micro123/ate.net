using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void ExportPcsReport(string storage, HistoryReport report, ReportTemplate template, string path)
    {
        var token = (_stop = new()).Token;
        Status = "正在核验原始记录与报告…";
        Transport();
        Shell.Find<Button>("Pause").IsEnabled = false;
        Pending = Task.Run(async () =>
        {
            string message, level;
            try
            {
                await report.ExportAsync(storage,report.Origin!,template,path,token);
                message = "已导出打印版    " + Path.GetFileName(path);
                level = "记录";
            }
            catch (OperationCanceledException) { message = "已取消导出"; level = "停止"; }
            catch (Exception e) { message = "导出失败    " + e.Message; level = "错误"; }
            _dispatcher.TryPost(() =>
            {
                _stop?.Dispose();
                _stop = null;
                Transport();
                Log.Write(level,message);
                Status = message;
            });
        });
    }

    private void PcsOverview(ScrollViewer board, HistoryReport report, Action<int> show)
    {
        var pcs = report.Pcs!;
        var pages = pcs.Chapters.Chunk(10).ToArray();
        var pageByRow = report.Pages.SelectMany((page, index) => page.Select(row => (row.Id,index))).ToDictionary(p => p.Id,p => p.index);
        void Open(int page)
        {
            var list = new Panel { Padding = new(16), Spacing = 5 };
            list.Add(PcsTitle(report.Title), Hint(report.Identity + "    /    " + pcs.Version),
                PcsBand(PcsLine("1.6*,1*",PcsCell(pcs.Summary),PcsCell($"试验条件待补充 {pcs.Issues.Length} 项"))),
                Hint("仿真、回环与回放仅供复核。点击项目编号查看对应明细。"));
            if (pages.Length > 1)
            {
                string[] labels = pages.Select((p,i) => $"第 {i+1} / {pages.Length} 页    {p[0].Heading}").ToArray();
                var jump = PcsChoice(labels,labels[page]);
                ChangePcsSelection(jump,Open);
                list.Add(jump);
            }
            const string cols = "1.5*,1.4*,1*,1*,.8*";
            list.Add(PcsBand(SpecLine(cols, ["项目","方法 / 要求","来源","已录 / 工况","结论"])));
            if (pages.Length > 0)
                foreach (var ch in pages[page])
                {
                    var select = Row(ch.Heading, () => show(pageByRow[ch.Rows[0].Id]));
                    select.ToolTipText = ch.Heading;
                    select.IsEnabled = ch.Rows.Length != 0;
                    uint color = ch.Status switch { "超限" => 0xB12230u, "待复核" => 0x975000u, "合格" => 0x026451u, _ => 0x526172u };
                    list.Add(PcsLine(cols,select,PcsCell($"{ch.Item.Method} / {ch.Item.Requirement}"),
                        PcsCell(ch.Sources.Length > 0 ? ch.Sources : "—"),PcsCell(ch.Coverage),PcsCell(ch.Status,color)));
                }
            list.Add(Row("查看全部复算明细", () => show(0)));
            if (pcs.Layout.Any(s => s is { Key: "charts", Visible: true })) ReportChart(pcs,list);
            list.Add(Section("打印版章节"), Hint(string.Join("　/　",pcs.Layout.Where(f => f.Visible).Select(f => PcsReport.Sections[f.Key]))));
            if (pcs.Issues.Length > 0) list.Add(Section("条件待复核"),Hint(string.Join("。",pcs.Issues)));
            if (report.Footer != null) list.Add(Hint(report.Footer));
            board.Content = list;
            board.VerticalOffset = 0;
        }
        Open(0);
    }

    private void ReportChart(PcsReport pcs, Panel list)
    {
        var charts = pcs.Charts().ToArray();
        if (charts.Length == 0) { list.Add(Hint("没有匹配的多点记录")); return; }
        var groups = PcsChoice(charts.Select(g => g.Chapter.Heading + "   " + g.Case.Id).ToArray(),"");
        var names = PcsChoice(charts[0].Channels,"");
        var scope = new CartesianChart { Height = 168 };
        var bounds = Hint("");
        PcsSeries? series = null;
        void Plot()
        {
            if (series == null || names.SelectedIndex < 0) return;
            var c = series.Condition;
            var key = (string)names.SelectedItem!;
            var unit = PcsCapture.Channels[key];
            var values = series.Channel(key);
            double period = c.Ordinal ? 1 : c.PeriodMs / 1000;
            var trace = new ChartSeries(key,key,new SampledData(values,0,period),unit);
            scope.Data = new([trace], c.Ordinal ? "序号" : "s");
            scope.Viewport = new(new(0, (values.Length-1)*period), PcsAxis([trace]));
            bounds.Text = $"{c.Capture!.Source}   {values.Length} 点   最小 {values.Min():G7} {unit}   最大 {values.Max():G7} {unit}";
        }
        void Load(int index)
        {
            var group = charts[index];
            series = null;
            names.Items = group.Channels;
            names.SelectedIndex = 0;
            series = group.Case.Capture!.Unpack(group.Case);
            Plot();
        }
        ChangePcsSelection(groups,Load);
        names.SelectionChanged += (_,_) => Plot();
        Load(0);
        list.Add(Section("曲线预览"), PcsLine("2*,*",groups,names),scope,bounds);
    }
}
