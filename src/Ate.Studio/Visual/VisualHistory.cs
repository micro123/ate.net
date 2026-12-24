using Ate.Views;
using Ate.Visual;
using Ate.Outputs;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    internal string RunnerStorage { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Ate.Net", "Runner", "Simulation");
    internal Task HistoryPending = Task.CompletedTask;

    private static int Outcome(RunSummary row) => !row.Complete || row.State != TestRunState.Completed ? 2 :
        row.Verdict switch { TestVerdict.Pass => 0, TestVerdict.Fail => 1, _ => 2 };

    private static Image CaptureImage(PanelImage image, bool compact)
    {
        using var png = new MemoryStream(image.Png, writable: false);
        var bitmap = BitmapImage.Load(png);
        return new Image
        {
            Name = "PanelCapture", AccessibleName = image.Title, Bitmap = bitmap,
            Height = compact ? 86 : Math.Min(180, bitmap.Height), ToolTipText = "原始附件 " + image.Artifact.ToString("N")
        };
    }

    private static Grid HistoryCells(params string[] values)
    {
        var cells = new Grid { ColumnSpec = "135,46,66,112,*,*" };
        for (int i = 0; i < values.Length; ++i)
        {
            var cell = new TextBlock { Text = values[i], Wrap = false,
                ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
            Grid.SetColumn(cell, i);
            cells.Add(cell);
        }
        return cells;
    }

    private void HistoryItems<T>(Panel lines, T[] items, Func<T,Control> row)
    {
        if (items.Length <= 24)
        {
            foreach (var item in items) lines.Add(row(item));
            return;
        }
        var chunks = items.Chunk(24).ToArray();
        var labels = chunks.Select((chunk,i) => $"第 {i+1} 页    {24*i+1}–{24*i+chunk.Length} / {items.Length}").ToArray();
        var pages = PcsChoice(labels,labels[0]);
        var content = new Border();
        void Open(int i)
        {
            var group = new Panel { Spacing=5 };
            foreach (var item in chunks[i]) group.Add(row(item));
            content.Child = group;
        }
        lines.Add(pages,content);
        ChangePcsSelection(pages,Open);
        Open(0);
    }

    private void CompareHistory(Panel lines, ArchivedRun baseline, ArchivedRun current)
    {
        if (!PcsComparison.Compatible(baseline,current))
        {
            lines.Add(Section("工程版本、参数或来源不一致，无法比较"));
            return;
        }
        var left = PcsComparison.Readings(baseline.Run);
        var right = PcsComparison.Readings(current.Run);
        lines.Add(Section($"当前 − 基准    {baseline.Run.DutId}"));
        var keys = left.Keys.Union(right.Keys).Select((key,i) => (Key:key, Index:i + 1)).ToArray();
        HistoryItems(lines,keys,pair =>
        {
            var k = pair.Key;
            string delta = !left.TryGetValue(k,out var a) ? "仅当前" : !right.TryGetValue(k,out var b) ? "仅基准" :
                $"{b-a:G7} {k.Unit}";
            string text = $"{pair.Index:00}   {k.Label}    {delta}";
            return new TextBlock { Text = text, ToolTipText = k.Path + "    " + text,
                Wrap = false, ScrollOnOverflow = true, Margin = new(7, 0) };
        });
    }

    internal RunJournal? Journal;

    private void ShowJournal(ScrollViewer board, ArchivedRun record, Guid? invocation = null)
    {
        if (Journal != null) return;
        var previous = board.Content;
        var offset = board.VerticalOffset;
        var scroll = board.VerticalScrollBarVisibility;
        var model = new JournalModel(record);
        var page = Journal = new RunJournal(model);
        Transport();
        var mode = page.Find<ComboBox>("Mode");
        var query = page.Find<TextBox>("Search");
        var entries = page.Find<DataGrid<int>>("Entries");
        void Focus(int index)
        {
            entries.SelectedKey = index;
            _dispatcher.TryPost(() =>
            {
                if (Journal == page && entries.SelectedKey == index && entries.SelectedIndex >= 0)
                    entries.ScrollIntoView(entries.SelectedIndex);
            });
        }
        void Update()
        {
            model.Resize(mode.SelectedIndex == 1, entries.Bounds.Width);
            model.Filter(mode.SelectedIndex == 1, query.Text);
            if (model.Lines.Length > 0) Focus(model.Lines[0].Index);
        }
        var back = page.Find<Button>("Return");
        if (invocation != null) back.Text = "返回数值监视";
        back.Click += (_, _) =>
        {
            board.VerticalScrollBarVisibility = scroll;
            board.Content = previous;
            board.VerticalOffset = offset;
            Journal = null;
            page.Dispose();
            Transport();
        };
        mode.SelectionChanged += (_, _) => Update();
        query.Observe(TextBox.TextProperty, _ => Update());
        entries.Observe(Control.BoundsProperty, e =>
        {
            if (e.NewValue.Width != e.OldValue.Width) model.Resize(mode.SelectedIndex == 1, e.NewValue.Width);
        });
        entries.SelectionChanged += (_, _) =>
        {
            if ((uint)entries.SelectedIndex < model.Lines.Length)
                model.Detail = model.Lines[entries.SelectedIndex].Detail;
        };
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        board.Content = page.Root;
        Update();
        if (invocation != null)
            Focus(record.Run.Steps.Select((s, index) => (s, index))
                .Single(pair => pair.s.Invocation.InvocationId == invocation).index);
    }

    private void History(Panel tools, ScrollViewer board, Panel props)
    {
        var source = Options(tools, "数据目录", ["Studio", "Runner"], "Studio");
        var query = Field(tools, "工程、序列号或批次", Project.Name);
        var filter = Options(tools, "运行结果", ["全部", "合格", "超限", "待复核"], "全部");
        var result = new Panel { Padding = new(10), Spacing = 3 };
        board.Content = result;
        result.Add(Section("点击查询读取本机归档"));
        int revision = 0;
        ArchivedRun? baseline = null;
        Button clear = null!;
        clear = Row("清除比较基准", () =>
        {
            baseline = null;
            Search();
        });
        clear.Visible = false;

        void Read<T>(Func<Task<T>> work, Action<T> render)
        {
            int request = ++revision;
            Status = "正在读取运行历史…";
            HistoryPending = Task.Run(async () =>
            {
                T value = default!;
                string? error = null;
                try { value = await work(); }
                catch (Exception ex) { error = ex.Message; }
                _dispatcher.TryPost(() =>
                {
                    if (request != revision || Shell.Find<ScrollViewer>("Tools").Content != tools) return;
                    if (error != null) { Status = error; Log.Write("错误", error); return; }
                    try { render(value); }
                    catch (Exception ex) { Status = ex.Message; Log.Write("错误", ex.Message); }
                });
            });
        }

        void Detail(RunArchive archive, RunSummary row, string storage)
        {
            Read(() => archive.ReadAsync(row.Key), record =>
            {
                var lines = new Panel { Padding = new(10), Spacing = 5 };
                var plan = PlanIdentity.Of(record.Run);
                void Identity(string label, string value)
                {
                    string display = value.Length > 32 ? string.Join("\n", value.Chunk(32).Select(c => new string(c))) : value;
                    lines.Add(Section(label), new TextBlock { Text = display, ToolTipText = value, Wrap = false,
                        ScrollOnOverflow = true, Margin = new(7, 0), FontSize = 13 });
                }
                lines.Add(Section($"{plan.Project}  v{plan.Version}    工位 {row.Station}    {row.Serial}"),
                    Section(SourceLabel(row)),
                    Section(record.Evidence), Section((record.IntegrityVerified ? "归档校验通过" : "归档待复核") +
                        (record.ReportVerified ? "    报告校验通过" : "    报告未核验")));
                foreach (var step in record.Run.Steps)
                    if (step.Outputs.GetValueOrDefault("omitted")?.Text is { } reason)
                        lines.Add(Hint("未执行    " + step.Outputs.GetValueOrDefault("title")?.Text + "    " + reason));
                if (record.IntegrityVerified)
                    lines.Add(Row("回放测量数据", () => Guard(() => OpenMonitor(record))));
                if (record.IntegrityVerified && record.ReportVerified)
                    lines.Add(Row("另存为测试数据文件…", () =>
                    {
                        if (SaveData?.Invoke("results.atedata","atedata") is not { } path) return;
                        Read(async () =>
                        {
                            await DataFiles.DataExport.SaveAs(storage, row.Key.Batch, path, default);
                            return Path.GetFileName(path);
                        }, name => Status = "已另存 " + name);
                    }));
                if (record.IntegrityVerified && record.PanelImages.Length > 0)
                {
                    var images = record.PanelImages;
                    if (images.Length == 1)
                        lines.Add(Hint(images[0].Title + " · " + images[0].Control), CaptureImage(images[0], compact: true));
                    else
                    {
                        var titles = images.Select((item, i) => $"{i + 1}    {item.Title} · {item.Control}").ToArray();
                        var select = Options(lines, "面板截图", titles, titles[0]);
                        select.Name = "PanelCaptureList";
                        var preview = new Border { Child = CaptureImage(images[0], compact: true) };
                        select.SelectionChanged += (_, _) =>
                        {
                            if (select.SelectedIndex >= 0) preview.Child = CaptureImage(images[select.SelectedIndex], compact: true);
                        };
                        lines.Add(preview);
                    }
                }
                if (record.IntegrityVerified && record.Snapshot is { } frozen && (frozen.Display?.Pages.Length > 0 ||
                    frozen.Blocks.Any(b => b.Component != null)))
                {
                    void Replay(bool raw) => Guard(() => Read(async () =>
                    {
                        var fresh = await archive.ReadAsync(row.Key);
                        return (Record:fresh,Frame:VisualOutputs.History(fresh));
                    },x => ShowArchivedPages(x.Record,x.Frame,raw)));
                    if (frozen.Display?.Pages.Length > 0) lines.Add(Row("回放冻结页面",() => Replay(false)));
                    lines.Add(Row("查看原始结果",() => Replay(true)));
                }
                if(record.IntegrityVerified && record.Snapshot?.Program!=null)
                {
                    lines.Add(Section("调用与变量提交"));
                    foreach(var step in record.Run.Steps)
                        if(step.Outputs.GetValueOrDefault("program")?.Text is { } change)
                            lines.Add(Hint(step.Outputs.GetValueOrDefault("title")?.Text+"    "+change));
                }
                lines.Add(Row("查看过程记录", () => Guard(() => { LeaveDesigner(); ShowJournal(board, record); })));
                if (record.IntegrityVerified && record.Run.PlanId == VisualRun.PlanId && record.Run.State == TestRunState.Completed)
                {
                    lines.Add(Row("设为比较基准", () =>
                    {
                        baseline = record;
                        clear.Visible = true;
                        clear.ToolTipText = $"{row.Serial}    {row.Key.Batch:N}";
                        Status = $"比较基准    {row.Serial}    {row.Key.Batch:N}    选择另一条记录查看差值";
                    }));
                    if (record.Snapshot is { } snapshot && snapshot.InspectionPlan() is { } pcs)
                    {
                        if (record.ReportVerified)
                            lines.Add(Row("导出归档报告",() => Guard(() =>
                            {
                                if (ChoosePreviewPath?.Invoke() is not { } path) return;
                                if (!path.EndsWith(".html",StringComparison.OrdinalIgnoreCase)) path += ".html";
                                var template = snapshot.Template ?? PcsPlan.StandardReport;
                                ExportPcsReport(storage,HistoryReport.Build(template,row.Key,record),template,path);
                            })));
                        var cases = pcs.Cases.Where(c => c.Capture != null).ToArray();
                        if (cases.Length != 0)
                        {
                            var labels = cases.Select(c => c.Id + "    " + c.Capture!.Source).ToArray();
                            var choice = PcsChoice(labels,labels[0]);
                            lines.Add(choice,Row("导出工况 CSV", () => Guard(() =>
                            {
                                var c = cases[choice.SelectedIndex];
                                if (ChooseRecording?.Invoke(c.Id + ".csv") is not { } path) return;
                                Read(async () =>
                                {
                                    var fresh = await archive.ReadAsync(row.Key);
                                    if (!fresh.IntegrityVerified || fresh.Snapshot?.Digest() != plan.Digest)
                                        throw new InvalidDataException("归档记录已变化，请重新查询");
                                    PcsCsv.Export(path,c);
                                    return Path.GetFileName(path);
                                }, file => Status = "已导出工况    " + file);
                            })));
                        }
                    }
                    if (baseline != null && baseline.Run.StationRunId != record.Run.StationRunId)
                        CompareHistory(lines, baseline, record);
                }
                foreach (var error in record.Run.Errors) lines.Add(new TextBlock { Text = error, Wrap = true });
                var measures = record.Run.PlanId is "script-bench" or Visual.VisualRun.PlanId ? ScriptBench.Rows(record.Run) : Metric.Rows(record.Run);
                lines.Add(Section($"明细 {measures.Length} 项    超限 {measures.Count(m => m.Verdict == TestVerdict.Fail)} 项"));
                HistoryItems(lines, measures, item => new TextBlock { Text = $"{item.Status}   {item.Label}\n{item.Reading}   {item.Rule}", Margin = new(7, 3),
                        Foreground = Color.FromRgb(item.Verdict == TestVerdict.Fail ? 0xAB291Cu : 0x253950u), Wrap = true });
                Identity("批次", row.Key.Batch.ToString("N"));
                Identity("运行", row.Key.Run.ToString("N"));
                Identity("工程摘要", plan.Digest);
                if (record.Snapshot?.DeviceRoles != null)
                {
                    if (record.Run.Inputs.TryGetValue("panelDigest", out var panel)) Identity("面板安装摘要", panel.Text!);
                    if (record.Run.Inputs.TryGetValue("packageId", out var package)) Identity("运行包", package.Text!);
                    if (record.Run.Inputs.TryGetValue("stationProfileHash", out var profile)) Identity("工位配置", profile.Text!);
                    foreach (var evidence in record.Run.Steps.Select(s => s.Outputs).Where(v => v.ContainsKey("identity"))
                                 .DistinctBy(v => v["identity"].Text))
                    {
                        Identity($"{evidence["resource"].Text} · {evidence["transport"].Text!.ToUpperInvariant()}", evidence["identity"].Text!);
                        Identity(evidence["driver"].Text!, evidence["driverDigest"].Text!);
                    }
                }
                var inspector = Shell.Find<ScrollViewer>("Inspector");
                inspector.Content = lines;
                inspector.VerticalOffset = 0;
                Status = $"{row.Serial}    {record.Evidence}";
            });
        }

        void Search()
        {
            LeaveDesigner();
            clear.Visible = baseline != null;
            string origin = (string)source.SelectedItem!;
            string storage = source.SelectedIndex == 1 ? RunnerStorage : _storage;
            var archive = new RunArchive(storage);
            string text = query.Text;
            int choice = filter.SelectedIndex;
            Journal?.Dispose();
            Journal = null;
            Transport();
            board.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            board.Content = result;
            Shell.Find<ScrollViewer>("Inspector").Content = props;
            Read(() => archive.SearchAsync(text), index =>
            {
                var rows = index.Rows.Where(row => choice == 0 || Outcome(row) == choice - 1).ToArray();
                string summary = $"{origin}    {rows.Length} 条记录    {index.Processing} 批处理中    {index.Unavailable} 批不可读";
                Status = summary;
                void Show(int start)
                {
                    var list = new Panel { Padding = new(10), Spacing = 3 };
                    list.Add(Section(summary + "    点击记录复核归档"));
                    foreach (var group in rows.GroupBy(row => row.Station).OrderBy(g => g.Key))
                    {
                        var n = Enumerable.Range(0, 3).Select(i => group.Count(x => Outcome(x) == i)).ToArray();
                        var bar = new Grid { ColumnSpec = "68,*,225", Height = 24 };
                        var chart = new Grid { ColumnSpec = string.Join(",", n.Select(x => x == 0 ? "0" : x + "*")),
                            Margin = new(4, 6) };
                        uint[] colors = [0x087B62, 0xC44233, 0x8595A5];
                        for (int i = 0; i < n.Length; ++i)
                        {
                            var part = new Border { BackgroundColor = Color.FromRgb(colors[i]) };
                            Grid.SetColumn(part, i);
                            chart.Add(part);
                        }
                        var count = new TextBlock { Text = $"合格 {n[0]}   超限 {n[1]}   待复核 {n[2]}", Margin = new(8, 0),
                            Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
                        Grid.SetColumn(chart, 1);
                        Grid.SetColumn(count, 2);
                        bar.Add(new TextBlock { Text = "工位 " + group.Key, VerticalAlignment = Alignment.Center }, chart, count);
                        list.Add(bar);
                    }
                    if (start > 0) list.Add(Row("上一页", () => Show(start - 30)));
                    var header = HistoryCells("开始时间", "工位", "结果", "来源 / 范围", "工程", "序列号");
                    header.Margin = new(8, 6);
                    header.Height = 24;
                    list.Add(header);
                    foreach (var row in rows.Skip(start).Take(30))
                    {
                        var button = Row("", () => Detail(archive, row, storage));
                        button.HorizontalContentAlignment = Alignment.Stretch;
                        var cells = HistoryCells(row.Start.ToLocalTime().ToString("MM-dd HH:mm:ss"), row.Station,
                            Outcome(row) switch { 0 => "合格", 1 => "超限", _ => "待复核" }, SourceLabel(row), row.Plan?.Project ?? "", row.Serial);
                        button.Content = cells;
                        list.Add(button);
                    }
                    if (start + 30 < rows.Length) list.Add(Row("下一页", () => Show(start + 30)));
                    board.Content = list;
                    board.VerticalOffset = 0;
                }
                Show(0);
            });
        }
        tools.Add(Key("查询", Search), Row("全部工程", () => { query.Text = ""; Search(); }), clear);
        query.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Key != (int)SimpleSharp.Gui.Key.Enter) return;
            e.Handled = true;
            Search();
        };
    }

    private static string SourceLabel(RunSummary row) => (row.Simulation ? "仿真" : "实测") +
        (row.Coverage == null ? "" : " · 部分 " + row.Coverage);
}
