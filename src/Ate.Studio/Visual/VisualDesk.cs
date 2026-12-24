using System.Globalization;
using Ate.Controls;
using Ate.Views;
using Ate.Outputs;
using Ate.Visual;
using Ate.Devices;
using Ate.Simulation;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Core;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed partial class VisualDesk
{
    internal readonly VisualShell Shell;
    internal VisualProject Project { get; private set; } = new("Untitled", []);
    internal string Selected = "";
    internal string Page = "测试序列";
    internal string Station = "A";
    internal StationProfile? Stations { get; private set; }
    internal Func<bool, string?>? ChooseStations;
    private string[] StationIds => Stations?.Stations ?? StationProfile.Legacy(Project.Operation.Order);
    private readonly string _storage;
    private readonly IUiDispatcher _dispatcher;
    private readonly Stack<VisualProject> _undo = [], _redo = [];
    private readonly Image _pauseIcon;
    private Panel? _navigation;
    private readonly Dictionary<string, Button> _navigationTabs = [];
    private bool _allPages;
    private (string Page, bool All, bool Program, bool Inspection, bool Display) _navigationState;
    private string? _path, _saved;
    private CancellationTokenSource? _stop;
    private bool _running;
    internal Task Pending = Task.CompletedTask;
    internal Func<string?>? Choose;
    internal Func<string?>? ChooseBenchFile;
    internal Action? Scripts;
    private TextBox Name => Shell.Find<TextBox>("ProjectName");
    internal string Status { get => Shell.Find<TextBlock>("Message").Text; set => Shell.Find<TextBlock>("Message").Text = value; }
    internal LogView Log { get; }
    internal string? LastPackage { get; private set; }
    internal bool Busy => _stop != null || _targets?.Locked == true;
    private string Folder => Path.Combine(_storage, "visual");
    private VisualProject? _checkedSnapshot;
    private string _checkedDigest = "";
    private bool Dirty => _saved != ProjectDigest || Project.Name != Name.Text;
    private string ProjectDigest
    {
        get
        {
            if (!ReferenceEquals(Project, _checkedSnapshot))
            {
                _checkedDigest = Project.Digest();
                _checkedSnapshot = Project;
            }
            return _checkedDigest;
        }
    }

    public VisualDesk(string storage, IUiDispatcher dispatcher)
    {
        _storage = storage;
        _dispatcher = dispatcher;
        Shell = new(this);
        Log = new LogView(Shell.Find<TextBox>("LogSearch"), Shell.Find<ComboBox>("LogStation"),
            Shell.Find<ComboBox>("LogLevel"), Shell.Find<TextBlock>("LogCount"), Shell.Find<Button>("LogReset"));
        Log.Feedback = text => Status = text;
        Log.Locate = line =>
        {
            if (line.Step is not { } step || Busy) { Status = line.Detail; return; }
            Guard(() =>
            {
                var node = Project.Blocks.FirstOrDefault(b => b.Id == step.Id);
                if (node == null || Project.Resolve(node) != step)
                {
                    Status = "原步骤已变更    " + line.Detail;
                    return;
                }
                LocateStep(node.Id);
                Status = line.Detail;
            });
        };
        Shell.Find<Border>("Output").Child = Log;
        Name.Observe(TextBox.TextProperty, _ =>
        {
            UpdateHeader();
            if (RemoteSelected) Transport();
        });
        DebugControls();
        _pauseIcon = ToolbarIcons();
        InitTargets();
        void Bind(string key, Action action)
        {
            Shell.Find<Button>(key).Click += (_, _) => Guard(action);
            Shell.Find<MenuItem>(key + "Menu").Click += (_, _) => Guard(action);
        }
        Shell.Find<MenuItem>("ProjectViewMenu").Click += (_, _) => OpenProjectView();
        Shell.Find<Button>("DebugProjectView").Click += (_, _) => OpenProjectView();
        Shell.Find<MenuItem>("CloseProjectMenu").Click += (_, _) => Guard(CloseProject);
        Shell.Find<MenuItem>("SignalExampleMenu").Click += (_, _) => Guard(LoadSignalExample);
        Shell.Find<MenuItem>("EnvironmentMenu").Click += (_, _) => Guard(() => { _environmentView = "设备需求"; ProgramGo("测试环境"); });
        Shell.Find<Button>("MorePages").Click += (_, _) =>
        {
            _allPages = !_allPages;
            Navigation();
        };
        Shell.Find<MenuItem>("StationMenu").Click += (_, _) => Guard(ConfigureStations);
        Shell.Find<MenuItem>("ResetMenu").Click += async (_, _) =>
        {
            var reset=await Shell.Find<DockLayout>("Workspace").Workspace.ResetAsync();
            if (!ViewClosed) Status=reset.Succeeded ? "已恢复默认停靠布局。" : "无法恢复停靠布局，请先结束当前操作。";
        };
        Shell.Find<Button>("Target").Click += (_, _) => Guard(() =>
        {
            if (RemoteSelected) { ToggleTargets(); return; }
            var ids = StationIds;
            SelectTarget(ids[(Array.IndexOf(ids, Station) + 1) % ids.Length]);
            Refresh();
        });
        var themeMenu=Shell.Find<MenuItem>("ThemeMenu");
        themeMenu.Click += (_, _) =>
        {
            bool teal=!StudioUi.Accent.Equals(Color.FromRgb(0x006859));
            Application.Current!.Theme=ConsoleBindings.StudioTheme(teal);
            themeMenu.Text=teal?"切换为蓝色主题":"切换为青绿主题";
            if (!Busy && (Page is "使用引导" or "设备扩展" || Page=="测试序列" && BlankProject)) Refresh();
        };
        Shell.Find<MenuItem>("GuideMenu").Click += (_, _) => Guard(() => { Page = "使用引导"; Refresh(); });
        Bind("Check", () => CheckPlan(publish: false));
        Bind("New", () => Replace(new("Untitled", []), null));
        Shell.Find<MenuItem>("FromBenchMenu").Click += (_, _) => Guard(ImportBench);
        Shell.Find<MenuItem>("DeviceExtensionsMenu").Click += (_, _) => Guard(() => { Page = "设备扩展"; Refresh(); });
        Shell.Find<MenuItem>("AgentMenu").Click += (_, _) => ShowCollaboration();
        Shell.Find<MenuItem>("WorkflowMenu").Click += (_, _) => ShowWorkflows();
        Shell.Find<MenuItem>("WorkflowMcpMenu").Click += (_, _) => ShowWorkflows(startMcp:true);
        Shell.Find<Button>("WorkflowMcp").Click += (_, _) => ShowWorkflows(startMcp:true);
        Shell.Find<MenuItem>("DataMenu").Click += (_, _) => OpenData();
        Bind("Open", () => { if (Choose?.Invoke() is { } path) OpenProject(path); });
        Bind("Example", () => Replace(VisualExamples.LoadSweep(), null));
        Bind("Scripts", () => Scripts?.Invoke());
        Bind("Save", Save);
        Shell.Find<MenuItem>("SaveAsMenu").Click += (_, _) => Guard(SaveAs);
        Bind("Publish", () => CheckPlan(publish: true));
        Bind("Undo", () => Restore(_undo, _redo));
        Bind("Redo", () => Restore(_redo, _undo));
        LoadFavorites();
        Replace(Project, null);
        RecentProjects();
        RecoveryMenu();
    }

    private void Navigation()
    {
        var navigation = Shell.Find<ScrollViewer>("Tabs");
        if (_navigation == null)
        {
            var tabs = _navigation = new Panel { Padding = new(6), Spacing = 1 };
            foreach (var (page, icon) in Pages)
            {
                var tab = Row(page, () =>
                {
                    if (_running && page is "数值监视" or "测试序列" or "工程视图")
                    {
                        if (Page == page) return;
                        string status = Status;
                        if (page == "测试序列" && Paused) LocateStep(Selected);
                        else { Page = page; Refresh(); }
                        Status = status;
                        return;
                    }
                    Guard(() =>
                    {
                        if (page == "工程文件" && Page != page) _lastEditor = Page;
                        Page = page;
                        Refresh();
                    });
                });
                Decorate(tab, icon);
                tabs.Add(tab);
                _navigationTabs[page] = tab;
            }
            navigation.Observe(Control.BoundsProperty, e =>
            {
                if (e.NewValue.Width != e.OldValue.Width && e.NewValue.Width > 0)
                    Shell.Find<DockItem>("ProjectPane").Title = e.NewValue.Width < 172 ? "工程" : "工程资源管理器";
                if (e.NewValue.Width != e.OldValue.Width || e.NewValue.Height != e.OldValue.Height)
                    _dispatcher.TryPost(BringActiveTab);
            });
            navigation.Content = tabs;
        }
        bool program = Project.Program != null;
        if (_navigationState == (Page, _allPages, program, Project.HasInspectionPlan, HasDisplay)) return;
        _navigationState = (Page, _allPages, program, Project.HasInspectionPlan, HasDisplay);
        Shell.Find<Button>("MorePages").Text = _allPages ? "收起辅助页面" : "全部页面…";
        foreach (var (page, tab) in _navigationTabs)
        {
            bool selected = page == Page;
            bool primary = page switch
            {
                "测试环境" or "规格库" or "视图设计" or "报告" or "运行历史" => true,
                "测试流程" or "测试项库" => program,
                "测试序列" => !program,
                "检测方案" => Project.HasInspectionPlan,
                "工程视图" => HasDisplay,
                _ => false
            };
            tab.Visible = selected || primary || _allPages && !(program && page == "积木") && page != "工程视图";
            tab.NormalColor = tab.BorderColor = selected ? Color.FromRgb(0xDCECFB) : Color.White;
            tab.Foreground = Color.FromRgb(selected ? 0x075FABu : 0x253950u);
        }
        if (!_allPages) navigation.VerticalOffset = 0;
        _dispatcher.TryPost(BringActiveTab);
    }

    private void BringActiveTab()
    {
        var navigation = Shell.Find<ScrollViewer>("Tabs");
        if (_navigation == null || navigation.Content != _navigation || navigation.ViewportHeight <= 0 ||
            !_navigationTabs.TryGetValue(Page, out var tab) || tab.Bounds.Height <= 0) return;
        navigation.BringIntoView(tab);
    }

    private void LocateStep(string id)
    {
        var node = Project.Blocks.Single(b => b.Id == id);
        while (node.Parent != "")
        {
            _collapsed.Remove(node.Parent);
            node = Project.Blocks.Single(b => b.Id == node.Parent);
        }
        Page = "测试序列";
        Select(id);
        var tree = (TreeDataGrid<string>)Shell.Find<ScrollViewer>("Board").Content!;
        if (tree.SelectedIndex >= 0) tree.ScrollIntoView(tree.SelectedIndex);
    }

    internal void Guard(Action? action = null)
    {
        try
        {
            if (Shell.Find<Border>("DataWorkspace").Visible || Shell.Find<Border>("Collaboration").Visible ||
                Shell.Find<Border>("WorkflowArea").Visible) return;
            if (Shell.Find<Border>("StationSettings").Visible || Shell.Find<Border>("RemotePage").Visible) return;
            if (Busy) { Status = "请先停止当前任务"; return; }
            CommitDraft();
            action?.Invoke();
        }
        catch (Exception error) { Status = error.Message; Log.Write("错误", error.Message); }
    }

    private void Replace(VisualProject project, string? path, bool saveCurrent = true)
    {
        if (saveCurrent && _saved != null && Dirty) Save();
        StopSharing();
        RememberDocument();
        _pendingTarget = false;
        _targetDraft = null;
        _targetProfile = null;
        InstrumentTarget = null;
        Project = project;
        Stations = null;
        Name.Text = project.Name;
        _path = path;
        _saved = ProjectDigest;
        _breakpoints.Clear(); _watched.Clear(); _variables.Clear(); _preview = null;
        ResetMonitor();
        _copied = [];
        _roleSelection = null;
        _compositeEditor = null;
        _browseRoles = false;
        _newRole = null;
        _programKey = _itemId = "";
        _programView = "主测试";
        _channelIndex = 0;
        _upgrade = null;
        _pcsPage = "项目清单";
        _pcsNumber = 0;
        _measureCode = _measureLocation = "";
        _caseId = "";
        _showFindings = false;
        _findingsPage = 0;
        _csvDraft = null;
        _pcsGroup = "全部项目";
        _pcsQuery = "";
        _designCards = false; _card = -1;
        ResetDesigner();
        ResetLibraries();
        _undo.Clear(); _redo.Clear(); _collapsed.Clear();
        Selected = Project.Blocks.FirstOrDefault()?.Id ?? "";
        _environmentView = "设备需求";
        _allPages = false;
        Page = project.Program==null ? "测试序列" : "测试流程";
        RestoreDocument();
        foreach (string area in new[] { "Tools", "Board", "Inspector" })
            Shell.Find<ScrollViewer>(area).Content = null;
        LastPackage = null;
        Log.ClearLog();
        Log.ResetFilters();
        Refresh();
    }

    private void ImportBench()
    {
        if (ChooseBenchFile?.Invoke() is not { } file) return;
        var bytes = RunPackage.ReadSnapshot(file, 512 * 1024, default);
        using var doc = System.Text.Json.JsonDocument.Parse(bytes);
        NewDeviceProject(doc.RootElement.TryGetProperty("Version", out var version) && version.GetInt32() is 2 or 3 or 4 or 5
            ? DeviceAuthor.FromDraft(DriverDraft.Open(bytes))
            : SimulationRuntime.FromBench(BenchSettings.Open(bytes)));
    }

    internal void NewDeviceProject(VisualProject project)
    {
        VisualRun.Check(project);
        Replace(project, null);
        _saved = "";
        UpdateHeader();
        Status = project.HasPanel ? "本机 A 工位    ·    可离线编辑。拾取和联合仿真须在安装时启用直流监视器。" :
            "已复制驱动和模拟参数。工位单独配置，回环端口自动分配。";
    }

    internal void Edit(VisualProject next, string? selected = null)
    {
        next = next.Sync().WithSchema();
        next.Validate();
        DeviceSelection.CheckRebind(Project, next);
        if ((next.HasInspectionPlan || next.Tables != null || next.Libraries != null || next.DeviceRoles != null) && next.Bytes().Length > next.MaximumBytes)
            throw new InvalidDataException($"工程超过 {next.MaximumBytes / 1_000_000} MB，修改未写入，请减少附件或按项目拆分");
        _upgrade = null;
        PreservePreview(next);
        StopSharing();
        _undo.Push(Project); _redo.Clear();
        Project = next;
        Selected = selected ?? Selected;
        ResetReadings();
        Checkpoint();
        Refresh();
    }
    private void Restore(Stack<VisualProject> source, Stack<VisualProject> target)
    {
        if (!source.TryPop(out var snapshot)) return;
        StopSharing();
        target.Push(Project);
        _upgrade = null;
        PreservePreview(snapshot);
        Project = snapshot with { Name = Project.Name };
        _compositeEditor = null;
        ResetReadings();
        Checkpoint();
        if (!Project.Blocks.Any(b => b.Id == Selected)) Selected = Project.Blocks.FirstOrDefault()?.Id ?? "";
        Refresh();
    }

    internal static Button Key(string text, Action action, int width = 0)
    {
        var button = new Button { Text = text, Height = 34 };
        if (width > 0) button.Width = width;
        button.Click += (_, _) => action();
        return button;
    }
    internal static TextBox Field(Panel panel, string label, string value)
    {
        var box = new TextBox { Text = value, Height = 34 };
        panel.Add(new TextBlock { Text = label }, box);
        return box;
    }
    internal static ComboBox Options(Panel panel, string label, string[] choices, string value)
    {
        var select = new ComboBox { Items = choices, SelectedIndex = Math.Max(0, Array.IndexOf(choices, value)), Height = 34 };
        panel.Add(new TextBlock { Text = label }, select);
        return select;
    }
    internal static double Number(TextBox box) => double.Parse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
    internal static string N(double d) => d.ToString("G", CultureInfo.InvariantCulture);
    internal static Button Row(string text, Action click, bool active = false)
    {
        var button = Key(text, click);
        button.Height = 32;
        button.Padding = new(7, 0, 5, 0);
        button.NormalColor = button.BorderColor = active ? Color.FromRgb(0xDCECFB) : Color.White;
        button.Foreground = Color.FromRgb(active ? 0x075FABu : 0x253950u);
        button.HorizontalContentAlignment = Alignment.Start;
        button.CornerRadius = 2;
        return button;
    }
    internal static TextBlock Section(string title) => new()
    {
        Text = title, Foreground = Color.FromRgb(0x42627B), Margin = new(7, 9, 0, 3), FontSize = 13
    };
    internal static string Label(BlockKind kind) => kind switch
    {
        BlockKind.Group => "子流程", BlockKind.Sweep => "遍历数值", BlockKind.IfFail => "如果超限",
        BlockKind.Call => "调用已有流程", BlockKind.Repeat => "重复执行", BlockKind.Continue => "跳过本轮",
        BlockKind.Parallel => "并行执行", BlockKind.Cleanup => "结束与异常收尾",
        BlockKind.Component => "组合节点",
        BlockKind.Device => "设备方法",
        BlockKind.Panel => "界面操作",
        BlockKind.Inspection => "PCS 检测项目",
        BlockKind.Channel => "记录通道", BlockKind.Window => "截取时间窗",
        BlockKind.IfInside => "如果在区间内", BlockKind.IfOutside => "如果在区间外",
        BlockKind.IfPass => "如果合格", BlockKind.Break => "跳出循环", BlockKind.Supply => "设置电源",
        BlockKind.Load => "设置负载", BlockKind.Read => "测量电压", BlockKind.Check => "上下限判定",
        BlockKind.ErrorPercent => "偏差复核", BlockKind.Wait => "等待 (ms)", BlockKind.Note => "记录值", BlockKind.Report => "报告数值",
        BlockKind.Retest => "重新测量", BlockKind.Capture => "采集正弦波", BlockKind.Filter => "三点平均",
        BlockKind.Mean => "平均值", BlockKind.Minimum => "最小值", BlockKind.Maximum => "最大值", BlockKind.StdDev => "标准差",
        BlockKind.CrossingFrequency => "交越频率", BlockKind.DutyCycle => "正占空比",
        BlockKind.Constant => "数值常量", BlockKind.Absolute => "取绝对值", BlockKind.Add => "相加", BlockKind.Subtract => "相减",
        BlockKind.Multiply => "相乘", BlockKind.Divide => "相除", BlockKind.Ratio => "百分比",
        BlockKind.Lesser => "两数取小", BlockKind.Greater => "两数取大", BlockKind.ConvertUnit => "单位换算",
        BlockKind.Rms => "有效值", BlockKind.Span => "峰峰值", BlockKind.Spectrum => "频谱主频", BlockKind.Gain => "增益", BlockKind.Script => "JS 表达式", BlockKind.Probe => "产品测项", _ => kind.ToString()
    };
    // Only a refresh of the same list keeps the viewport. New pages, details
    // and documents start at the top, even if they use the same scroll viewer.
    private class EditorList(string key) : Panel
    {
        private string Key { get; } = key;

        internal void Show(ScrollViewer view)
        {
            float top = view.Content is EditorList previous && previous.Key == Key ? view.VerticalOffset : 0;
            using var update = view.BeginPropertyUpdate();
            view.Content = this;
            // The new panel has not been measured yet. The VerticalOffset setter
            // would clamp to zero. Arrange clamps the property to the new extent.
            if (top > 0) view.SetValue(ScrollViewer.VerticalOffsetProperty, top);
        }
    }

    private Panel NewInspector()
    {
        var inspector = Shell.Find<ScrollViewer>("Inspector");
        if (Page is "测试序列" or "积木" or "流程图" or "数据流" or "组合设备")
        {
            var fields = new EditorList(Page + "/" + Selected) { Spacing = 8, Padding = new(12) };
            fields.Show(inspector);
            return fields;
        }
        var panel = new Panel { Spacing = 8, Padding = new(12) };
        inspector.Content = panel;
        return panel;
    }

    internal void Refresh()
    {
        if (_pendingTarget && InstrumentsEditor is { Changed:true } draft)
            _targetDraft = draft.Draft();
        InstrumentsEditor?.Cancel();
        InstrumentsEditor = null;
        _currentDeck = null;
        LeaveMonitor();
        LeaveDesigner();
        Journal?.Dispose();
        Journal = null;
        var ids = StationIds;
        if (!ids.Contains(Station)) Station = ids[0];
        if (InstrumentTarget is { } applied && (applied.Station != Station ||
            applied.Selection.ProjectHash != ProjectDigest || _targetProfile != Stations))
            _pendingTarget = true;
        if (!_pendingTarget) _targetDraft = null;
        Log.SetStations(RemoteSelected ? _targets!.Stations : ids);
        _draft = null;
        _treeBinding?.Dispose();
        _treeBinding = null;
        // A structured program has a single read-only expansion, including old saved "积木" locations.
        if (Project.Program != null && Page == "积木") Page = "测试序列";
        Navigation();
        Shell.Find<DockItem>("FlowDocument").Title = Project.Program != null && Page == "测试序列" ? "展开序列" : Page;
        UpdateHeader();
        var tools = new EditorList(Page) { Spacing = 4, Padding = new(6) };
        var board = Shell.Find<ScrollViewer>("Board");
        tools.Show(Shell.Find<ScrollViewer>("Tools"));
        var props = NewInspector();
        Status = $"{OperationLabel}   /   {Page}    {Project.Blocks.Length} 节点    {(Dirty ? "已修改" : Project.Name)}    ·    切换工程时自动保存，退出时确认修改";
        Transport();
        board.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        board.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        if (Page == "使用引导") { Guide(tools,board,props); return; }
        if (Page == "工程引用") { LibrariesPage(tools,board,props); return; }
        if (Page is "测试环境" or "测试流程" or "测试项库") { ProgramPage(tools, board, props); return; }
        if (Page == "设备扩展") { DeviceExtensionsPage(tools, board, props); return; }
        if (Page == "设备角色") { DeviceRolesPage(tools, board, props); return; }
        if (Page == "组合设备") { CompositePage(tools,board,props); return; }
        if (Page == "工程文件") { ProjectTree(tools, board, props); return; }
        if (Page == "运行历史") { History(tools, board, props); return; }
        if (Page == "数值监视") { Monitor(tools, board, props); return; }
        if (Page == "工程视图") { ProjectView(tools,board,props); return; }
        if (Page == "视图设计") { DesignPage(tools, board, props); return; }
        if (Page == "检测方案") { PcsWorkspace(tools, board, props); return; }
        if (Page == "仪器") Instruments(tools, board, props);
        else if (Page == "台架") Bench(tools, board, props);
        else if (Page == "规格库") Specifications(tools, board, props);
        else if (Page == "操作台") OperatorEditor(tools, board, props);
        else if (Page == "报告") ReportEditor(tools, board, props);
        else if (Page == "产品模板")
        {
            var list = new Panel { Padding = new(18), Spacing = 8 };
            var joint = Row("联合仿真 · 直流监视器与万用表", () => Guard(() => NewDeviceProject(ModuleExample.Panel())));
            Decorate(joint, "dc-panel");
            list.Add(Section("设备工程"),
                Row("双路信号直连 · FY3900 与示波器",()=>Guard(LoadSignalExample)),
                Row("直流模块 · 环境与参数化测试项",()=>Guard(LoadProgramExample)),
                Row("温度与电压 · 分时采集",()=>Guard(()=>OpenProgramExample(ModuleExample.Sensors()))),
                Row("上电与关断 · 设备占用块",()=>Guard(()=>OpenProgramExample(ModuleExample.OutputBlocks()))),
                Row("直流模块 · 四设备负载扫描", () => Guard(() => NewDeviceProject(ModuleExample.Create()))),
                joint,
                Row("空白设备工程", () => Guard(() =>
                {
                    Replace(new VisualProject("DeviceProject", []) { FaultStation = "" }, null);
                    _saved = "";
                    ManageRoles();
                })),
                Row("直流电压源 · SCPI 精度测试", () => Guard(() =>
                NewDeviceProject(SimulationRuntime.FromBench(BenchSettings.Default())))),
                Row("标准仪器 · 10 Ω 电阻与纹波", () => Guard(() => NewDeviceProject(InstrumentExamples.Circuit()))),
                Row("模拟协议 · Modbus、CAN 与串行帧", () => Guard(() => NewDeviceProject(InstrumentExamples.Frames()))),
                Row("从设备调试配置新建…", () => Guard(ImportBench)));
            list.Add(Section("从模板新建仿真工程"), Row("负载扫描 · 多工位视图", () => Guard(() => { Replace(ViewExamples.LoadSweep(), null); Page = "视图设计"; Refresh(); })));
            foreach (var m in ProductModels.All)
                list.Add(Row(m.Name + "     " + m.Points + " " + m.Unit, () => Guard(() => Replace(ProductModels.Create(m), null))));
            list.Add(Section("从空白工程逐项搭建"));
            foreach (var m in ProductModels.All)
                list.Add(Row("空白工程 · " + m.Name, () => Guard(() => Replace(ProductModels.Empty(m), null))));
            list.Add(Section("声明式组件"),
                Row("PCS · 效率组件与功率趋势",() => Guard(() =>
                {
                    Replace(EfficiencyLibrary.Example(),null);
                    Page="视图设计";
                    Refresh();
                })));
            PcsTemplates(list);
            board.Content = list;
        }
        else Flow(tools, board, props);
    }

    private void Flow(Panel tools, ScrollViewer board, Panel props)
    {
        if(Project.Program!=null)
        {
            tools.Add(Section("执行展开预览"),Hint("在流程中编辑调用，在测试项库编辑方法。"),
                Row("打开测试流程",()=>Guard(()=>ProgramGo("测试流程"))),
                Row("打开测试项库",()=>Guard(()=>ProgramGo("测试项库"))));
            board.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
            board.Content=Page switch
            {
                "流程图"=>FlowGraph(tools),"数据流"=>FlowGraph(tools,true),_=>SequenceTable()
            };
            if(Project.Blocks.FirstOrDefault(n=>n.Id==Selected) is {} active) Properties(props,active);
            return;
        }
        Border? overview = null;
        if (Page is "流程图" or "数据流" && Project.Blocks.Length > 1)
            tools.Add(overview = new Border { Height = 94 });
        if (Page == "测试序列" && !Project.HasPanel && ProductModels.All.FirstOrDefault(m => m.Id == Project.Model) is { } product)
            ProductTools(tools, product);
        var palette = Toolbox(tools);
        board.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        bool welcome = Page=="测试序列" && BlankProject;
        board.VerticalScrollBarVisibility = welcome ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        var fields = Project.Blocks.FirstOrDefault(x => x.Id == Selected) is { } node ? Properties(props, node) : null;
        if (Page == "积木")
        {
            StackEditor(palette, board, fields).Show(board);
            return;
        }
        board.Content = Page switch
        {
            "数据流" => FlowGraph(tools, true), "流程图" => FlowGraph(tools),
            _ when welcome => StartSequence(props), _ => SequenceTable()
        };
        if (overview != null) overview.Child = new GraphOverview((SimpleSharp.Gui.Charts.NodeGraph)board.Content);
        EnableToolDrops(palette, board.Content);
    }
    internal void Select(string id) { Selected = id; Refresh(); }
    private Block NewBlock(BlockKind kind, string? reserved = null)
    {
        var id = "n" + Enumerable.Range(1, 514).First(i => reserved != "n" + i && Project.Blocks.All(b => b.Id != "n" + i));
        return new Block(id, kind, Label(kind), Value: kind switch { BlockKind.Capture or BlockKind.Gain => 1, BlockKind.Supply => 5.01, BlockKind.ErrorPercent => 5, BlockKind.Repeat => 3, _ => 0 },
            Low: kind == BlockKind.Window ? 0 : kind == BlockKind.ErrorPercent ? -1 : 4.95,
            High: kind == BlockKind.Window ? 1000 : kind == BlockKind.ErrorPercent ? 1 : 5.05,
            Unit: kind switch { BlockKind.Load or BlockKind.Sweep => "A", BlockKind.ErrorPercent => "%", BlockKind.Wait => "ms", BlockKind.Repeat => "次", _ => Signals.OutputUnit(kind, "V") },
            Code: kind == BlockKind.Script ? "input" : "",
            Values: kind == BlockKind.Sweep ? "0,0.5,1" : "");
    }
    private Grid? Properties(Panel panel, Block b)
    {
        panel.Add(new TextBlock { Text = b.Title, FontSize = 19 }, new TextBlock { Text = "常规    " + Label(b.Kind) + "  ·  " + b.Id, Foreground = Color.FromRgb(0x456280) });
        WatchValues(panel);
        if(Project.Program is {} program)
        {
            var op=program.Expand().Operations[b.Id];
            panel.Add(Section("执行展开预览"),Hint(Summary(b)));
            if(op.Item!=null) panel.Add(Row("编辑测试项 · "+op.Item.Title,()=>Guard(()=>ProgramGo("测试项库",op.Item.Id,op.Step!.Node.Id))));
            panel.Add(Row("编辑测试流程",()=>Guard(()=>ProgramGo("测试流程",key:op.Call?.Node.Id??b.Id))));
            DebugProperties(panel,b);
            return null;
        }
        var title = Field(panel, "显示名称", b.Title);
        if (b.Component != null) return ComponentProperties(panel,b,title);
        var readPanel = b.Panel == null ? null : PanelFields(panel, b);
        var channels = b.Kind == BlockKind.Channel ? Signals.Sources(Project).ToArray() : [];
        var channel = b.Kind != BlockKind.Channel ? null : Options(panel, "工况 / 通道",
            ["请选择已采集的通道", ..channels.Select(c => c.Key)], b.Values);
        if (channel != null && channels.Length == 0) panel.Add(Hint("在检测方案中添加工况并导入记录。"));
        if (b.Kind == BlockKind.Inspection)
        {
            var item = PcsCatalog.Resolve(b);
            panel.Add(Section($"检测方法  GB/T 34133  §{item.Method}"),
                Section($"技术要求  GB/T 34120  §{item.Requirement}"));
            panel.Add(Row("打开检测方案", () => Guard(() => ShowPcs("项目清单"))));
            panel.Add(Row("编辑工况表", () => Guard(() =>
            {
                _pcsNumber = PcsCatalog.Resolve(b).Number;
                ShowPcs("工况表");
            })));
            panel.Add(Row("填写检查证据", () => Guard(() =>
            {
                _pcsNumber = item.Number;
                ShowPcs("检查证据");
            })));
        }
        var role = b.Action == null ? null : Project.DeviceRoles!.Single(r => r.Id == b.Device);
        var domain = role == null ? null : role.Driver.Domain;
        var available = domain?.Available(role!.Link).FirstOrDefault(p => p.Action == b.Action);
        var primitive = available ?? domain?.Resolve(b.Action);
        var devices = role == null
            ? new[] { "内置模拟" }.Concat(Project.Devices.Where(d => d.Kind == SimDriver.Role(b.Kind)).Select(d => d.Id)).ToArray()
            : Project.DeviceRoles!.Where(r => r.Driver.Interface == role.Driver.Interface).Select(r => r.Id).ToArray();
        if (devices.Length > 1 || role != null || HasInputPort(b) || b.Loop || b.Kind is BlockKind.Wait or BlockKind.Capture or BlockKind.Constant)
            panel.Add(Section("输入与参数"));
        var device = role != null ? Options(panel, "设备角色 · " + domain!.Title, devices, b.Device) :
            devices.Length > 1 ? Options(panel, "模拟仪器", devices, b.Device) : null;
        if (role != null)
        {
            device!.AccessibleName = "设备角色";
            panel.Add(Hint($"{role.Driver.Id}  v{role.Driver.Version}  {role.Link.Model}\n{DriverDraft.Signature(primitive!.Method)}"));
            if (available == null) panel.Add(Hint("此型号不支持该步骤，请先改绑再启用。"));
            if (primitive.Protect) panel.Add(Hint("宿主会登记关断，并在结束时核验。"));
            panel.Add(Row("编辑设备角色…", () => Guard(() => ManageRoles(role.Id))),
                Row("工位与仪器…", () => Guard(ConfigureStations)));
        }
        var readFields = primitive?.Form is { } form ? DeviceParameterEditor.Add(panel, form, b.Settings!) : null;
        var prior = Signals.Candidates(Project, b);
        bool binary = ScalarMath.Binary(b.Kind);
        bool convert = b.Kind == BlockKind.ConvertUnit;
        string Source(Block node) => node.Title + " · " + node.Id + (binary || convert ? "  " + node.Unit : "");
        string[] Sources() => [binary ? "未连接" : "未连接 / 固定值", ..prior.Select(Source)];
        var operators = Enum.GetValues<BlockKind>().Where(ScalarMath.Binary).ToArray();
        string Display(BlockKind kind) => Label(kind) + "    " + ScalarMath.Formula(kind);
        var operation = binary ? Options(panel, "运算", operators.Select(Display).ToArray(), Display(b.Kind)) : null;
        var targetUnit = convert ? Options(panel, "目标单位", ScalarMath.Units, b.Unit) : null;
        var input = !HasInputPort(b) ? null : Options(panel, binary ? "输入 A" : b.Kind == BlockKind.Call ? "已执行的子流程" : "输入变量", Sources(),
            prior.FirstOrDefault(x => x.Id == b.Input) is { } source ? Source(source) : "");
        var inputB = !binary ? null : Options(panel, "输入 B", Sources(),
            prior.FirstOrDefault(x => x.Id == b.InputB) is { } other ? Source(other) : "");
        string Expression(Block n) => ScalarMath.Expression(n, prior) +
            (n.InputB == null || n.Input == "" ? "" : "    →    " + n.Unit);
        var formula = binary ? new TextBlock { Text = Expression(b), Wrap = true, Foreground = Color.FromRgb(0x075FAB) } : null;
        if (formula != null) panel.Add(formula);
        string SourceId() => input is { SelectedIndex: > 0 } ? prior[input.SelectedIndex - 1].Id : "";
        ComboBox? option = null;
        List<(double Value, string Text)> choices = [];
        if (primitive is { Input:not null } && (primitive.WaveSlot || primitive.Options != null))
        {
            if (primitive.WaveSlot)
            {
                choices.Add((0, "0 · 内置正弦"));
                foreach (var wave in (role!.Waveforms ?? []).OrderBy(w => w.Slot))
                    if (wave.Slot <= primitive.Maximum) choices.Add((wave.Slot, $"{wave.Slot} · {wave.Name}"));
                panel.Add(Row("编辑任意波…", () => Guard(() =>
                {
                    var current = Project.Blocks.Single(s => s.Id == b.Id);
                    EditWaves(current.Device,(int)current.Value);
                })));
            }
            else choices.AddRange(primitive.Options!.Select(o => (o.Value, $"{o.Title} · {N(o.Value)}")));
            option = Options(panel,primitive.WaveSlot ? "选择波形槽" : "固定选项",choices.Select(c => c.Text).ToArray(),"");
            option.Name = primitive.WaveSlot ? "StepWave" : "StepOption";
            option.SelectedIndex = choices.FindIndex(c => c.Value == b.Value);
            if (input != null)
            {
                option.IsEnabled = SourceId() == "";
                input.SelectionChanged += (_,_) => option.IsEnabled = SourceId() == "";
            }
        }
        var value = primitive?.Input != null && option == null ? Field(panel, $"固定值 · {primitive.Minimum} 至 {primitive.Maximum} {primitive.Unit}", N(b.Value)) :
            b.Panel?.Operation == PanelOperation.Enter ? Field(panel, "固定值 · 0 至 30 V", N(b.Value)) :
            b.Kind == BlockKind.Repeat ? Field(panel, "重复次数", N(b.Value)) :
            b.Kind == BlockKind.Constant ? Field(panel, "常量值", N(b.Value)) :
            b.Kind is BlockKind.Supply or BlockKind.Load or BlockKind.Wait or BlockKind.ErrorPercent or BlockKind.Note or BlockKind.Gain or BlockKind.Capture or BlockKind.Probe
            ? Field(panel, b.Kind switch { BlockKind.Supply => "电源电压 (V)", BlockKind.Load => "固定电流 (A)", BlockKind.Wait => "时长 (ms)", BlockKind.Capture => "正弦峰值 (V)", BlockKind.Gain => "增益倍数", BlockKind.Probe => Project.Model == "Converter" ? "负载 (A)" : "通道", _ => "参考值" }, N(b.Value)) : null;
        var sampling = b.Sampling ?? WaveSampling.Original;
        if (b.Panel?.Operation == PanelOperation.Enter)
        {
            value!.Name = "PanelVoltage";
            value.AccessibleName = "面板设定电压";
            value.IsEnabled = input!.SelectedIndex <= 0;
            input.SelectionChanged += (_, _) => value.IsEnabled = input.SelectedIndex <= 0;
        }
        var sampleCount = b.Kind == BlockKind.Capture ? Field(panel,"采样点数",sampling.Count.ToString()) : null;
        var samplePeriod = b.Kind == BlockKind.Capture ? Field(panel,"采样周期 (ms)",N(sampling.PeriodMs)) : null;
        var frequency = b.Kind == BlockKind.Capture ? Field(panel,"正弦频率 (Hz)",N(sampling.Hertz)) : null;
        WaveSampling? Sampling()
        {
            if (sampleCount == null) return null;
            if (!int.TryParse(sampleCount.Text,out int n)) throw new InvalidDataException("采样点数应为整数");
            var next = new WaveSampling(n,Number(samplePeriod!),Number(frequency!));
            return next == WaveSampling.Original ? null : next;
        }
        var code = b.Kind == BlockKind.Script ? Field(panel, "可信 JS 表达式（输入 input）", b.Code) : null;
        var unit = b.Kind is BlockKind.Check or BlockKind.Read or BlockKind.Sweep or BlockKind.Gain or BlockKind.Script or BlockKind.Report
            or BlockKind.Constant or BlockKind.Absolute or BlockKind.IfInside or BlockKind.IfOutside ? Field(panel, "单位", b.Unit) : null;
        string OutputUnit() => unit?.Text ?? targetUnit?.SelectedItem as string ?? b.Unit;
        void UpdateSource()
        {
            if (input == null) return;
            string selected = SourceId();
            prior = Signals.Candidates(Project, b with { Unit = OutputUnit() });
            input.Items = Sources();
            input.SelectedIndex = 1 + Array.FindIndex(prior, x => x.Id == selected);
            if (selected != "" && input.SelectedIndex == 0) Status = "单位已改变，请重新选择兼容的输入变量";
        }
        unit?.Observe(TextBox.TextProperty, _ => UpdateSource());
        if (targetUnit != null) targetUnit.SelectionChanged += (_, _) => UpdateSource();
        if (b.Judge) panel.Add(Section("判定限值"));
        if (b.Condition) panel.Add(Section("条件区间（含两端）"));
        string[] specs = ["手动限值", ..Project.Specs.Where(s => s.Model == "" || s.Model == Project.Model).Select(s => s.Name).Distinct()];
        var binding = b.Judge && specs.Length > 1 ? Options(panel, "绑定规格", specs, b.Spec) : null;
        bool window = b.Kind == BlockKind.Window;
        var low = (b.Judge || b.Condition || window) && b.Spec == "" ? Field(panel, window ? "起点 (ms)" : "下限", N(b.Low)) : null;
        var high = (b.Judge || b.Condition || window) && b.Spec == "" ? Field(panel, window ? "终点 (ms，不含)" : "上限", N(b.High)) : null;
        if (b.Spec != "") panel.Add(Section(Summary(Project.Resolve(b))));
        var points = b.Kind == BlockKind.Sweep ? Field(panel, "遍历值（逗号分隔）", b.Values) : null;
        BlockKind Operator() => operation is { SelectedIndex: >= 0 } ? operators[operation.SelectedIndex] : b.Kind;
        Block Parameters() => ScalarMath.Connect(b with
        {
            Kind = Operator(),
            Settings = readFields?.Invoke(),
            Sampling = Sampling(),
            Code = code?.Text ?? b.Code,
            Spec = binding is { SelectedIndex: > 0 } ? specs[binding.SelectedIndex] : "",
            Device = device is { SelectedIndex: >= 0 } && (role != null || device.SelectedIndex > 0) ? devices[device.SelectedIndex] : "",
            Title = binary && title.Text == Label(b.Kind) ? Label(Operator()) : title.Text,
            Value = option is { SelectedIndex: >= 0, IsEnabled:true } ? choices[option.SelectedIndex].Value :
                value == null || b.Panel?.Operation == PanelOperation.Enter && SourceId() != "" ? b.Value : Number(value),
            Unit = channel is { SelectedIndex: > 0 } ? channels[channel.SelectedIndex - 1].Unit : OutputUnit(),
            Low = low == null ? b.Low : Number(low), High = high == null ? b.High : Number(high),
            Values = channel == null ? points?.Text ?? b.Values : channel.SelectedIndex > 0 ? channels[channel.SelectedIndex - 1].Key : ""
        }, SourceId(), inputB is { SelectedIndex: > 0 } ? prior[inputB.SelectedIndex - 1].Id : null, prior);
        Block Read() => readPanel == null ? Parameters() : readPanel(Parameters());
        if (!window) ParameterEditor(panel, points, low, high);
        var updatePreview = SignalPreview(panel, b);
        var apply = Key("应用参数", () => Guard());
        var discard = Row("放弃本次输入", () => { Inspect(b); Status = "已放弃本次输入"; });
        var error = new TextBlock { Wrap = true, Foreground = Color.FromRgb(0xB3271C), Visible = false };
        discard.Visible = false;
        void Changed()
        {
            _draft = Read;
            discard.Visible = true;
            try
            {
                var next = ReadDraft();
                if (formula != null) formula.Text = Expression(next);
                updatePreview?.Invoke(next);
                if (next == b)
                {
                    _draft = null;
                    discard.Visible = false;
                }
                error.Visible = false;
                apply.IsEnabled = true;
            }
            catch (InvalidDataException ex)
            {
                if (formula != null) formula.Text = "请检查公式输入";
                updatePreview?.Invoke(null);
                error.Text = ex.Message;
                error.Visible = true;
                apply.IsEnabled = false;
            }
            UpdateHeader();
            if (RemoteSelected) Transport();
        }
        foreach (var box in panel.Children.OfType<TextBox>()) box.Observe(TextBox.TextProperty, _ => Changed());
        foreach (var combo in panel.Children.OfType<ComboBox>()) combo.SelectionChanged += (_, _) => Changed();
        apply.NormalColor = apply.BorderColor = Color.FromRgb(0x075FAB);
        apply.HoverColor = Color.FromRgb(0x004986);
        apply.Foreground = Color.White;
        panel.Add(error, apply, discard, Row(b.Container ? "删除节点及子步骤" : "删除节点", () => Guard(DeleteSelected)));
        panel.Add(Row(b.Disabled ? "启用步骤" : "禁用步骤", () => Guard(ToggleDisabled)));
        if (Components.ComponentRules.Supported(b.Kind))
            panel.Add(Row("提取为组合节点",() => Guard(ExtractSelected)));
        panel.Add(Section("调试"));
        if(!Project.HasInspectionPlan && !Project.HasPanel) panel.Add(Row("提取为测试项…",()=>Guard(PreviewItem)));
        DebugProperties(panel, b);
        if (Page != "积木") return null;
        if (low != null && high != null) return BrickFields((window ? "起点" : "下限", low), (window ? "终点" : "上限", high));
        if (points != null) return BrickFields(("遍历值", points));
        if (value != null && (b.Input == "" || b.Kind is BlockKind.ErrorPercent or BlockKind.Probe or BlockKind.Gain))
            return BrickFields((b.Kind switch { BlockKind.ErrorPercent => "参考值", BlockKind.Gain => "倍数",
                BlockKind.Probe => Project.Model == "Converter" ? "负载 A" : "通道", _ => "数值 " + b.Unit }, value));
        return BrickFields(("名称", title));
    }
    internal void ReplaceBlock(Block b) => Edit(Project with { Blocks = Project.Blocks.Select(n => n.Id == b.Id ? b : n).ToArray() }, b.Id);

    private void SelectTarget(string id)
    {
        InstrumentsEditor?.Cancel();
        InstrumentsEditor = null;
        _targetDraft = null;
        Station = id;
        ResetReadings();
        _viewResult = null;
    }

    private void Transport()
    {
        string? archivedStation = ArchivedDeck?.CurrentStation ?? _review?.Run.StationId ?? Journal?.ViewModel.Station;
        _pauseIcon.Bitmap = DesktopIcons.Bitmap(Paused ? "play" : "pause");
        Shell.Find<Button>("Pause").Text = Paused ? "继续" : "暂停";
        Shell.Find<Button>("Pause").IsEnabled = Shell.Find<MenuItem>("PauseMenu").IsEnabled = _running;
        bool overlay = Shell.Find<Border>("RemotePage").Visible;
        bool edit = !Busy && !overlay;
        foreach (string id in new[] { "New","Open","Save","Example","Scripts","Publish","Check","WorkflowMcp" })
            Shell.Find<Button>(id).IsEnabled = Shell.Find<MenuItem>(id + "Menu").IsEnabled = edit;
        UpdateCloseCommand();
        foreach (string id in new[] { "SaveAsMenu","SignalExampleMenu","EnvironmentMenu","StationMenu","GuideMenu","ResetMenu","FromBenchMenu","DeviceExtensionsMenu" })
            Shell.Find<MenuItem>(id).IsEnabled = edit;
        Shell.Find<Button>("Undo").IsEnabled = Shell.Find<MenuItem>("UndoMenu").IsEnabled =
            edit && (_draft != null || _undo.Count > 0);
        Shell.Find<Button>("Redo").IsEnabled = Shell.Find<MenuItem>("RedoMenu").IsEnabled = edit && _redo.Count > 0;
        Name.IsEnabled = edit;
        Shell.Find<Button>("Step").IsEnabled = Shell.Find<MenuItem>("StepMenu").IsEnabled = archivedStation == null && (!Busy || Paused);
        Shell.Find<ScrollViewer>("Inspector").IsEnabled = !Busy;
        Shell.Find<ScrollViewer>("Board").IsEnabled = !_previewingPanel && (!Busy || Page != "积木");
        var target = Shell.Find<Button>("Target");
        target.Text = "工位  " + (archivedStation ?? Station);
        target.ToolTipText = target.Text + "  ·  单击切换工位";
        target.IsEnabled = !Busy && StationIds.Length > 1 && archivedStation == null;
        Shell.Find<Button>("Run").Text = Physical ? "实测" : OperationLabel == "复算" ? "复算" : "仿真";
        Shell.Find<Button>("Run").ToolTipText = _pendingTarget ? "请先应用执行目标" : OperationLabel + "    F5";
        Shell.Find<MenuItem>("ProjectViewMenu").IsEnabled = HasDisplay && !RemoteSelected && !overlay && (!Busy || _running);
        Shell.Find<Button>("DebugProjectView").Visible = InDebugLayout && HasDisplay && !RemoteSelected;
        Shell.Find<Button>("DebugProjectView").Text = Page == "工程视图" ? "测试序列" : "工程视图";
        Shell.Find<Button>("Run").IsEnabled = archivedStation == null && !Busy;
        Shell.Find<MenuItem>("RunMenu").IsEnabled = archivedStation == null && (!Busy || Paused);
        Shell.Find<Button>("Stop").IsEnabled = Shell.Find<MenuItem>("StopMenu").IsEnabled = Busy;
        var entry = Shell.Find<Button>("RemoteKey");
        entry.Text = _targets?.Label ?? "目标";
        entry.IsEnabled = Shell.Find<MenuItem>("RemoteMenu").IsEnabled = _stop == null;
        entry.Foreground = _targets?.Stale == true ? Color.FromRgb(0xB42339) : Application.Current!.Theme.Foreground;
        entry.ToolTipText = RemoteSelected ? _targets!.NameOfTarget : "管理本机和远程 Runner";
        if (RemoteSelected) RemoteTransport(archivedStation != null);
        else Shell.Find<MenuItem>("RunMenu").Text = Physical ? "实测或继续" : "仿真或继续";
        if (_pendingTarget && !RemoteSelected && !Busy)
        {
            Shell.Find<Button>("Run").IsEnabled = Shell.Find<MenuItem>("RunMenu").IsEnabled = false;
            Shell.Find<Button>("Step").IsEnabled = Shell.Find<MenuItem>("StepMenu").IsEnabled = false;
        }
        if (overlay)
        {
            target.IsEnabled = false;
            if (!RemoteSelected)
            {
                Shell.Find<Button>("Run").IsEnabled = Shell.Find<MenuItem>("RunMenu").IsEnabled = false;
                Shell.Find<Button>("Step").IsEnabled = Shell.Find<MenuItem>("StepMenu").IsEnabled = false;
            }
        }
        DebugTransport(overlay);
    }

    private void Stop()
    {
        if (_stop != null) _stop.Cancel();
        else if (_targets?.CanSignal == true) _targets.Signal("Stop");
        else if (_targets is { Locked:false }) _targets.CancelWork();
    }
    internal void Start()
    {
        if (RemoteSelected) { RequestDebug(false); return; }
        if (ArchivedDeck != null) throw new InvalidOperationException("历史只读，请先返回工程");
        var selection = ExecutionTarget();
        _variables.Clear(); _preview = null;
        _viewResult = null;
        ResetMonitor();
        _liveReadings = new();
        var source = Project;
        var station = Station;
        var profile = Stations;
        var serial = source.RequiredSerial is { Length: > 0 } known ? known : (Physical ? "LOCAL-" : "SIM-") + station;
        _pageData = HasDisplay ? new(source,serial) : null;
        _running = true;
        var token = (_stop = new()).Token;
        if (Physical || _next != null || _breakpoints.Count > 0) BeginDebug();
        if (Page is "数值监视" or "工程视图" || ShowingInspectionResults) Refresh();
        string operation = OperationLabel;
        if (selection != null)
            foreach (var (id, reason) in selection.Omitted)
                Log.Write("未执行", source.Blocks.First(b => b.Id == id).Title + "    " + reason, station);
        Status = $"正在{operation}…"; Transport();
        Log.Write("开始", source.Name + "    草稿" + operation, station);
        Pending = Task.Run(async () =>
        {
            HistoryReport? preview = null;
            OutputFrame? finished = null;
            TestRunResult? result = null;
            MeasurementSeries[]? readings = null;
            string level, message;
            try
            {
                var plan = StationPlan.For(source, profile);
                StationInput[] inputs = [new(station, serial)];
                var session = source.HasPanel ? PanelHost.PreparePanel(source, plan, inputs) : null;
                var batch = await DataFiles.DataExport.Finish(VisualRun.Execute(_storage, source, inputs, token, observe: Observe,
                    stationsPlan: plan, preparedPanel: session, selection:selection));
                result = batch.Results.Single();
                ArchivedRun? record = null;
                if (source.Display != null || source.Template != null || source.Inspections != null || result.Steps.Any(s => s.Outputs.ContainsKey("wave")))
                {
                    var key = new RunKey(batch.Id, result.StationRunId);
                    record = await new RunArchive(_storage).ReadAsync(key);
                    if (source.Display != null && record.IntegrityVerified) finished = VisualOutputs.History(record);
                    if ((source.Template != null || source.Inspections != null) && result.State == TestRunState.Completed && result.EvidenceComplete)
                        preview = HistoryReport.Build(source.Template ?? PcsPlan.StandardReport, key, record);
                }
                readings = MeasurementBook.Read(result, source, record is { IntegrityVerified: true } ? record.Traces : []);
                level = result.State switch
                {
                    TestRunState.Cancelled => "停止",
                    TestRunState.Completed when result.Verdict == TestVerdict.Fail => "失败",
                    TestRunState.Completed when result.Verdict == TestVerdict.Pass && result.EvidenceComplete => "合格",
                    TestRunState.Completed => "待复核",
                    _ => "错误"
                };
                message = $"{source.Name}    {operation}结束    耗时 {(result.FinishedAt - result.StartedAt).TotalMilliseconds:F0} ms    {batch.DataFile?.Message}";
            }
            catch (OperationCanceledException) { level = "停止"; message = "已取消" + operation; }
            catch (Exception e) { level = "错误"; message = e.Message; }
            _dispatcher.TryPost(() =>
            {
                _running = false; _pause = false; _gate = null;
                _next = null; _position = null;
                _stop?.Dispose();
                _stop = null;
                _pageData = null;
                _viewResult = finished;
                EndDebug();
                HighlightStep(Selected);
                _preview = preview;
                FinishMonitor(result, readings);
                _viewResult = finished;
                if (Page == "视图设计") _previewMode = finished == null ? 1 : 3;
                if (Page is "报告" or "视图设计" or "工程视图" || ShowingInspectionResults) Refresh();
                else
                {
                    if (Page is "测试序列" or "流程图" or "数据流" or "积木" &&
                        Project.Blocks.FirstOrDefault(b => b.Id == Selected) is { } current) Inspect(current);
                    Transport();
                }
                if (result != null)
                    foreach (string error in result.Errors) Log.Write("错误", error, station);
                Log.Write(level, message, station);
                Status = $"工位 {station}    {level}    {message}";
            });
        });
    }

    private Task Observe(NodeEvent e, CancellationToken token)
    {
        if (e.Before)
        {
            if (_pageData != null) _dispatcher.TryPost(() => ObserveProject(e));
            return Before(e, token);
        }
        _dispatcher.TryPost(() =>
        {
            var b = e.Block;
            if(e.Variables!=null) Log.Write("变量",e.Variables,e.Station,b);
            ObserveProject(e);
            MonitorReading(e);
            if (b.HasOutput && !b.Wave) SetReading(b.Id,e.Value);
            Log.WriteFindings(e);
            string level = e.Verdict switch { TestVerdict.Pass => "合格", TestVerdict.Fail => "超限",
                TestVerdict.Indeterminate => "待复核", _ => "执行" };
            string value = !b.HasOutput
                ? "" : $"    {e.Value:G7} {b.Unit}";
            string limits = b.Judge ? $"    [{N(b.Low)}, {N(b.High)}]" : "";
            Log.Write(level, b.Title + value + limits + $"    {e.Elapsed.TotalMilliseconds:F2} ms", e.Station, b);
        });
        return Task.CompletedTask;
    }
}
