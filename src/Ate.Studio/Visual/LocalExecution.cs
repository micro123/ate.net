using Ate.Controls;
using Ate.Desktop;
using Ate.Devices;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;

namespace Ate;

public sealed partial class VisualDesk
{
    internal EnvironmentEditor? InstrumentsEditor { get; private set; }
    internal InstrumentTarget? InstrumentTarget { get; private set; }
    private bool _pendingTarget;
    private StationProfile? _targetProfile;
    private EnvironmentDraft? _targetDraft;
    private VisualOutputs? _pageData;
    private ViewDeck? _currentDeck;
    private bool _redrawQueued;
    private bool HasDisplay => Project.Display is { Pages.Length: > 0 };
    private bool Physical => !RemoteSelected && InstrumentTarget?.Live == true;
    private string OperationLabel => RemoteSelected ? "远程仿真" : InstrumentTarget?.Label ??
        (Project.HasInspectionPlan || Project.Tables != null && Project.Blocks.Any(b => b.Kind == BlockKind.Channel) ? "复算" : "仿真");

    internal void ConnectLocal(string project, string serial, string host, string port)
    {
        Guard(() =>
        {
            OpenProject(project);
            _environmentView = "设备需求";
            ProgramGo("测试环境");
            InstrumentsEditor!.Connect(serial,host,port);
        });
    }

    private void SetupExecution(Panel list, Panel props)
    {
        if (RemoteSelected)
        {
            list.Add(Hint("当前使用远程 Runner。请从「目标」切回本机，再配置本机仪器。"));
            return;
        }
        var editor = InstrumentsEditor = new EnvironmentEditor(Project, Station, InstrumentTarget, target =>
        {
            InstrumentTarget = target;
            _targetProfile = Stations;
            _pendingTarget = false;
            if (target?.Selection.Local is LocalInstruments local)
                local.Notify = ReportInstrument;
            ProgramGo(Project.Program == null ? "测试序列" : "测试流程");
            Status = $"工位 {Station}    已应用{OperationLabel}    按 F5 启动，F11 逐步调试";
        }, draft:_targetDraft, invalidate:_targetProfile != Stations);
        editor.ChangedTarget = () =>
        {
            _pendingTarget = true;
            Status = "执行目标尚未应用，确认运行范围后请点击「应用执行目标」。";
            UpdateHeader();
            Transport();
        };
        list.Add(editor);
        props.Add(Section("当前工位 · " + Station), Hint("可只接部分设备，选择可独立执行的测试项。连接检查不会改变输出。"),
            ProgramButton("取消目标修改", () => { _pendingTarget = false; Refresh(); }),
            ProgramButton("恢复整套仿真", () => { _pendingTarget = false; InstrumentTarget = null; Refresh(); }));
    }

    private void ReportInstrument(string text) => _dispatcher.TryPost(() =>
    {
        if (ViewClosed) return;
        Status = text;
        Log.Write("设备", text, Station);
    });

    private ExecutionSelection? ExecutionTarget()
    {
        if (_pendingTarget || InstrumentTarget != null && _targetProfile != Stations)
            throw new InvalidDataException("请在「测试环境」检查并应用执行目标。");
        InstrumentTarget?.Validate(Project, Station);
        return InstrumentTarget?.Selection;
    }

    private void OpenProjectView()
    {
        if (!HasDisplay || RemoteSelected) return;
        if (InDebugLayout) ShowDebugPage(Page == "工程视图" ? "测试序列" : "工程视图", _currentStep);
        else if (_running) { Page = "工程视图"; Refresh(); }
        else Guard(() => ProgramGo("工程视图"));
    }

    private void ProjectView(Panel tools,ScrollViewer board,Panel props)
    {
        if (!HasDisplay)
        {
            board.Content = Hint("工程尚未配置视图。");
            return;
        }
        tools.Add(ProgramButton("编辑工程视图",()=>ProgramGo("视图设计")),
            ProgramButton("打开测试序列",()=>ProgramGo("测试序列")));
        props.Add(Section("工位 " + Station), Hint("显示本次执行结果。运行时可在调试工具栏切换序列和工程视图。"));
        var deck = _currentDeck = new();
        board.HorizontalScrollBarVisibility = board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        board.Content = deck;
        deck.Configure(Project.Display!.Pages, OutputCatalog.For(Project), Project.Operation.Order, actualStations:[Station]);
        if (_pageData != null) deck.Show(VisualOutputs.Frame([_pageData]),live:true);
        else deck.Show(_viewResult ?? new(Guid.Empty,[]));
    }

    private void ObserveProject(NodeEvent e)
    {
        if (_pageData is not { } observer) return;
        observer.Observe(e);
        if (_currentDeck == null || _redrawQueued) return;
        _redrawQueued = true;
        _dispatcher.TryPost(() =>
        {
            _redrawQueued = false;
            if (_pageData == observer && !ViewClosed)
                _currentDeck?.Show(VisualOutputs.Frame([observer]),live:true);
        });
    }
}
