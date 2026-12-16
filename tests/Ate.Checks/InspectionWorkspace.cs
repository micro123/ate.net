using Ate;
using Ate.Components;
using Ate.Pcs.Analysis;
using Ate.Visual;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

internal static partial class VisualChecks
{
    internal static void InspectionWorkspace(string root,string[] args)
    {
        var prior = AppContext.GetData("Ate.ExtensionRoot");
        string directory = Path.Combine(root,"extensions");
        AppContext.SetData("Ate.ExtensionRoot",directory);
        try
        {
            var library = PcsAnalysis.Stage(directory);
            var file = Path.Combine(root,"PCS.atelib");
            library.Save(file);
            var profile = new PcsSession { Serial="MODEL-01",Site="仿真",Inspector="甲",Date=new(2026,1,1) };
            var plan = new PcsPlan { Category="A1",Session=profile }.SimulateMissing(11).SimulateMissing(34);
            var original = plan.Create("Before",[11,34,49]);
            string path = Path.Combine(root,"Before.atevis"),copy = Path.Combine(root,"Converted.atevis");
            original.Save(path);
            using var app = new PcsWorkspace(root);
            var desk = app.Desk;
            void Wait()
            {
                Check(desk.Pending.Wait(30000),"Inspection Studio task timeout");
                app.Ui.WaitForIdle();
                Check(!desk.Busy,desk.Status);
            }
            void Text(string area,string value)
            {
                var labels = app.Panel(area).Children.OfType<TextBlock>().Select(t => t.Text);
                Check(labels.Any(t => t.Contains(value)),value+" in "+string.Join("|",labels)+" "+desk.Status);
            }
            void Shot(string name)
            {
                if (args.Contains("--capture")) OutputPicture(app.Ui,"inspection-"+name);
            }
            void Section(string name,string expected)
            {
                var panel = library.Catalog!.Panels.Single(p => p.Title == name);
                app.Section(name);
                Text("Board",expected);
                Shot(panel.Key);
            }
            void Current(int n)
            {
                var combo = app.Panel("Tools").Children.OfType<ComboBox>().First();
                combo.SelectedIndex = Array.IndexOf(desk.Project.EnabledInspections(),n);
                app.Ui.WaitForIdle();
                Text("Board",PcsCatalog.Item(n).Title);
            }
            PcsPlan Authoring() => desk.Project.InspectionPlan()!;
            desk.ChooseLibraries = () => [file];
            app.Page("工程引用");
            app.Choose("Tools","添加引用");
            Check(desk.Project.Inspections == null && desk.Project.Operation.Order == "ABCD","reference only "+desk.Status);
            app.Choose("Inspector","为当前序列启用方案");
            Wait();
            Text("Board","ABCD  →  A");
            app.Choose("Inspector","确认启用方案");
            Check(desk.Project is { Pcs:null,Inspections:not null } && desk.Project.Operation.Order == "A",
                "enable on empty "+desk.Status);
            app.Button("Undo");
            Check(desk.Project.Operation.Order == "ABCD","restore normal stations");
            app.Button("Redo");
            app.Page("工程引用");
            app.Choose("Tools","效率检测");
            app.Choose("Inspector","添加到序列");
            Check(desk.Project.Blocks is [{ Component.Node:"efficiency",Kind:BlockKind.Component }] &&
                desk.Project.Blocks.Single().Component!.Inputs.Any(p => p.Table == "inspection_efficiency"),"tool binding "+desk.Status);
            app.Choose("Inspector","编辑工况表");
            app.Choose("Tools","仿真缺失工况");
            Wait();
            Check(Authoring().Cases.Length == 6 && desk.Project.Tables!.Sum(t => t.Records.Length)==6,"add records "+desk.Status);
            app.Button("Undo");
            Check(Authoring().Cases.Length == 0,"undo records");
            app.Button("Redo");
            VisualRun.Check(desk.Project);
            app.Open(path);
            app.Page("检测方案");
            app.Choose("Tools","升级为组件工程");
            Wait();
            Text("Board","转换 3 个检测步骤");
            Shot("upgrade");
            app.Choose("Tools","取消转换");
            Check(desk.Project.Digest() == original.Digest(),"cancel kept old document");
            app.Section("试验条件");
            var fields = app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children).OfType<TextBox>().ToArray();
            fields[4].Text="编辑中的仿真条件";
            app.Choose("Board","保存试验条件");
            plan = plan with { Session=profile with { Site="编辑中的仿真条件" } };
            Check(desk.Project.Pcs!.Session.Site == plan.Session.Site,"unsaved edits");
            app.Page("工程引用");
            app.Choose("Tools","添加引用");
            Wait();
            Text("Board","升级为组件工程");
            desk.ChooseSavePath = _ => path;
            app.Choose("Inspector","另存升级工程");
            Check(desk.Status.Contains("另存到新文件") && desk.Project.Schema == 1 &&
                File.ReadAllBytes(path).SequenceEqual(original.Bytes()),"overwrite refused "+desk.Status);
            desk.ChooseSavePath = _ => copy;
            app.Choose("Inspector","另存升级工程");
            Check(desk.Project.Name == "Converted" && desk.Project is { Pcs:null,Inspections:not null,Schema:2 } &&
                VisualProject.Read(copy).Digest() == desk.Project.Digest() && File.ReadAllBytes(path).SequenceEqual(original.Bytes()) &&
                LibraryFile.Encode(Authoring()).SequenceEqual(LibraryFile.Encode(plan)),"migration copy "+desk.Status);
            File.Delete(file);
            Check(!desk.Shell.Find<Button>("Target").IsEnabled && desk.Shell.Find<Button>("Run").Text == "复算","station policy");
            Text("Board","检测准备清单");
            Shot("prepare");
            Section("项目清单","已编排 3 项");
            var search = app.Panel("Tools").Children.OfType<TextBox>().Single();
            search.Text="损耗";
            app.Ui.WaitForIdle();
            app.Click(app.Panel("Board").Children.OfType<Grid>().Single(g => g.Visible).Children[0]);
            Check(desk.Project.Blocks is [..,{Component.Node:"item35"}] && desk.Project.EnabledInspections().Length == 4,
                "catalog row adds frozen node "+desk.Status);
            app.Button("Undo");
            Section("工况表","有功功率控制");
            app.Choose("Board","查看复算结果");
            Text("Board","暂无本次已核验结果");
            app.Choose("Inspector","复制工况");
            Check(Authoring().Cases.Length == plan.Cases.Length+1 && Authoring().Cases[^1].Capture == null,"duplicate draft");
            app.Button("Undo");
            Section("点表映射","点表映射");
            app.Choose("Inspector","应用点表");
            Check(Authoring().Cases[0].Input != null,"remember mapping "+desk.Status);
            Section("设备采集","离线输入");
            Check(!app.Panel("Inspector").Children.OfType<Button>().Any(b => b.Text.Contains("开始只读采集")),"offline only");
            app.Button("Undo");
            Section("采集记录","采集记录");
            Check(app.Panel("Board").Children.OfType<WaveformView>().Single().Data != null,"source plot");
            Section("时序曲线","时序曲线");
            Check(app.Panel("Board").Children.OfType<CartesianChart>().Single().Data!.Series.Count == 2,"event plot");
            Section("判据","判据");
            Section("试验条件","试验条件");
            Section("仪器清单","仪器");
            Section("检查证据","检查证据");
            app.Panel("Board").Children.OfType<TextBox>().First().Text = "仅限软件仿真";
            app.Panel("Inspector").Children.OfType<ComboBox>().Single().SelectedIndex=1;
            app.Choose("Inspector","保存检查记录");
            Check(desk.Project.Inspections!.Evidence.Length == 0 && desk.Status.Contains("材料编号"),"no proof "+desk.Status);
            app.Panel("Board").Children.OfType<TextBox>().Last().Text = "SIM-11";
            app.Choose("Inspector","保存检查记录");
            Check(desk.Project.Inspections!.Evidence is [{Observation:"仅限软件仿真"}] &&
                Authoring().Evidence[0].Scope == Authoring().ReviewScope(11),"store evidence "+desk.Status);
            Current(49);
            Section("专项读数","直接接触防护");
            var props = app.Panel("Inspector").Children.OfType<TextBox>().ToArray();
            props[0].Text="P1"; props[1].Text="SIM-49";
            var number = app.Panel("Board").Children.OfType<Grid>().SelectMany(g => g.Children).OfType<TextBox>().Single();
            number.Text="7";
            app.Choose("Inspector","添加测点");
            Check(desk.Project.Inspections.Readings.Length == 0 && desk.Status.Contains("超出范围"),"frozen form upper bound "+desk.Status);
            number.Text="2";
            app.Choose("Inspector","添加测点");
            Check(desk.Project.Inspections.Readings is [{Form:"barrier",Values:[2]}],"save reading "+desk.Status);
            Shot("forms");
            app.Page("工程引用");
            Check(!app.Panel("Tools").Children.OfType<Button>().Any(b => b.Text.StartsWith("移除未绑定表")),"protect inspection tables");
            app.Page("测试序列");
            desk.Select("pcs11");
            app.Ui.WaitForIdle();
            app.Choose("Inspector","插入配套视图");
            Check(desk.Project.Display?.Pages is [{Views.Length:4}],"four template views "+desk.Status);
            app.Page("检测方案");
            app.Section("工况表");
            Current(11);
            app.Button("Run");
            Wait();
            Text("Board","已核验    PCS-2023.3");
            Shot("results");
            app.Page("报告");
            Text("Board","PCS-2023.3");
            Shot("report");
            app.Button("Publish");
            Wait();
            Check(desk.LastPackage != null && RunPackage.Open(desk.LastPackage).Visual!.Digest() == desk.Project.Digest() &&
                File.ReadAllBytes(path).SequenceEqual(original.Bytes()),"frozen after editing "+desk.Status);
            var archive = new RunArchive(root);
            var record = archive.ReadAsync(archive.SearchAsync(desk.Project.Name).Result.Rows.Single().Key).Result;
            Check(record.Run.DutId == profile.Serial && record.ReportVerified,"serial and verification");
            AppContext.SetData("Ate.ExtensionRoot",Path.Combine(root,"removed"));
            app.Page("检测方案");
            app.Section("工况表");
            app.Button("Run");
            Wait();
            Check(desk.Status.Contains("pcs.analysis") && desk.Status.Contains("未登记"),"missing module "+desk.Status);
            Text("Board","暂无本次已核验结果");
            app.Page("运行历史");
            void History()
            {
                Check(desk.HistoryPending.Wait(20000),"history query");
                app.Ui.WaitForIdle();
            }
            app.Choose("Tools","查询");
            History();
            app.Click(app.Panel("Board").Children.OfType<Button>().Single());
            History();
            var report = Path.Combine(root,"replayed.html");
            desk.ChoosePreviewPath=() => report;
            app.Choose("Inspector","导出归档报告");
            Wait();
            Check(File.ReadAllText(report).Contains("PCS-2023.3"),"no module for playback "+desk.Status);
            var csv = Path.Combine(root,"T11.csv");
            desk.ChooseRecording=_ => csv;
            app.Choose("Inspector","导出工况 CSV");
            History();
            Check(File.ReadLines(csv).Count()==33001,"retained raw signal "+desk.Status);
            app.Choose("Inspector","回放冻结页面");
            History();
            app.Ui.WaitForIdle();
            Loaded(app.Ui,() => desk.ArchivedDeck?.Canvas is { Loading:false });
            Check(desk.ArchivedDeck!.Conclusion.Contains("历史回放"),"read-only replay");
            var canvas = desk.ArchivedDeck.Canvas!;
            string View(string path) => canvas.Page.Views.Single(v => v.Binding.Field == path).Id;
            canvas.View(View("cases")).SelectRow("T11-01");
            Loaded(app.Ui,() => !canvas.Loading);
            Check(canvas.View(View("cases.Pac")).Plot.Last == 32999,"replayed archived signal");
            Shot("replay");
            var alternate = library with
            {
                Version=2,
                Nodes=library.Nodes.Select(n => n.Managed is { } call ? n with
                {
                    Managed=call with { Module=call.Module with { Digest=new string('B',64) } }
                } : n).ToArray()
            };
            alternate.Save(file);
            var before = desk.Project.Digest();
            app.Page("工程引用");
            app.Choose("Tools","添加引用");
            var summary = app.Panel("Board").Children.OfType<Panel>().First();
            Check(summary.Children.OfType<TextBlock>().Any(t => t.Text.Contains("C11-01")) &&
                before == desk.Project.Digest(),"list affected signatures "+desk.Status);
            Shot("binding");
            app.Choose("Board","确认重绑并重新复核");
            Check(desk.Project.Libraries!.Single().Pin.Version == 2 && Authoring().Evidence[0].ApprovedRules !=
                Authoring().Evidence[0].CurrentRules,"new package and stale approval "+desk.Status);
            app.Page("检测方案");
            app.Section("检查证据");
            Text("Board","原结论不会自动沿用");
            app.Button("Undo");
            Check(before==desk.Project.Digest() && File.ReadAllBytes(path).SequenceEqual(original.Bytes()),
                "rebind undo restored original snapshot");
            var plain = plan.Create("NoPage",[34]).Upgrade(library).Project;
            var name = Path.Combine(root,"NoPage.atevis");
            plain.Save(name);
            app.Open(name);
            app.Button("Run");
            Wait();
            app.Page("运行历史");
            app.Choose("Tools","查询");
            History();
            app.Click(app.Panel("Board").Children.OfType<Button>().Single());
            History();
            Check(!app.Panel("Inspector").Children.OfType<Button>().Any(b => b.Text=="回放冻结页面"),"no invented pages");
            app.Choose("Inspector","查看原始结果");
            History();
            Check(desk.ArchivedDeck!.Canvas!.Page.Id.StartsWith("raw") && !desk.Shell.Find<Button>("Run").IsEnabled,
                "raw results available without a template or module");
            Console.WriteLine("Studio catalog activation, 12 panels, separate conversion, editing, verified results, publishing and replay passed");
        }
        finally { AppContext.SetData("Ate.ExtensionRoot",prior); }
    }
}
