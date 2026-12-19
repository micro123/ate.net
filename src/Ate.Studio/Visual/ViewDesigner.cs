using Ate.Controls;
using Ate.Outputs;
using Ate.Views;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using InputKey = SimpleSharp.Gui.Key;

namespace Ate;

public sealed partial class VisualDesk
{
    private int _pageIndex, _previewMode, _viewZoom = 100;
    private string _viewId = "", _fieldPath = "";
    private OutputAddress? _designSource;
    private OutputFrame? _viewResult;
    private bool _templateMode;
    private readonly HashSet<string> _marked = [];
    private float _previewX, _previewY;
    private bool _focusHandle;
    internal DesignSurface? Designer { get; private set; }
    internal OutputCanvas? DesignCanvas { get; private set; }
    internal ViewDeck? ArchivedDeck { get; private set; }
    private ViewDesign Views => Project.Display ?? new([],[]);
    private ViewPage CurrentPage => Views.Pages.ElementAtOrDefault(_pageIndex) ?? new("page1","页面 1",[]);

    private void LeaveDesigner()
    {
        if (Designer != null)
        {
            _previewX = Designer.Workspace.HorizontalOffset;
            _previewY = Designer.Workspace.VerticalOffset;
        }
        DesignCanvas?.Dispose();
        DesignCanvas = null;
        Designer = null;
        ArchivedDeck?.Clear();
        ArchivedDeck = null;
    }

    private void ResetDesigner()
    {
        LeaveDesigner();
        _pageIndex = _previewMode = 0;
        _designSource = null;
        _fieldPath = _viewId = "";
        _templateMode = false;
        _viewZoom = 100;
        _previewX = _previewY = 0;
        _marked.Clear();
        _viewResult = null;
    }

    private void PreservePreview(VisualProject next)
    {
        if (Project.WithDisplay(next.Display) != next) _viewResult = null;
    }

    private static string FreeKey(string prefix,IEnumerable<string> used)
    {
        var existing = used.ToHashSet();
        for (int i = 1; ; i++) if (!existing.Contains(prefix+i)) return prefix+i;
    }

    private void DesignPage(Panel tools,ScrollViewer board,Panel props)
    {
        _pageIndex = Math.Clamp(_pageIndex,0,Math.Max(0,Views.Pages.Length-1));
        var page = CurrentPage;
        var ports = OutputCatalog.For(Project);
        var order = Project.Operation.Order;
        var errors = page.Check(ports,order);
        if (_viewResult == null && _previewMode == 3) _previewMode = 0;
        var current = page.Views.FirstOrDefault(v => v.Id == _viewId) ?? page.Views.FirstOrDefault();
        _viewId = current?.Id ?? "";
        _marked.IntersectWith(page.Views.Select(v => v.Id));
        board.HorizontalScrollBarVisibility = board.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        var shell = Designer = new DesignSurface();
        board.Content = shell;
        var area = shell.Workspace;
        shell.Pages.Items = Views.Pages.Length > 0 ? Views.Pages.Select(p => p.Name).ToArray() : ["新页面"];
        shell.Pages.SelectedIndex = _pageIndex;
        shell.Preview.Items = _viewResult == null ? new[] { "示例预览","暂无数据","异常示例" } :
            ["示例预览","暂无数据","异常示例","本次仿真"];
        shell.Preview.SelectedIndex = _previewMode;
        shell.Preview.SelectionChanged += (_,_) => DeferDesign(() => { _previewMode = shell.Preview.SelectedIndex; Refresh(); });
        shell.Pages.SelectionChanged += (_,_) => DeferDesign(() => { SelectPage(shell.Pages.SelectedIndex); Refresh(); });
        shell.AddPage.Click += (_,_) => Guard(AddPage);
        shell.Group.Text = _templateMode ? "视图属性" : "组合模板";
        shell.Group.Click += (_,_) => Guard(() => { _templateMode = !_templateMode; Refresh(); });
        shell.Validate.Click += (_,_) => Guard(() =>
        {
            var issues = Views.Pages.SelectMany(p => p.Check(ports,order)).ToArray();
            if (issues.Length == 0)
            {
                Views.Check(Project);
                Status = $"绑定检查通过    {Views.Pages.Length} 页    {Views.Pages.Sum(p => p.Views.Length)} 个视图";
                return;
            }
            foreach (var error in issues) Log.Write("错误",error.ToString());
            LocateIssue(issues[0]);
        });
        shell.Source.Text = _previewMode switch
        {
            3 => "已校验的仿真记录", 1 => "等待数据", 2 => "异常示例 · 未执行", _ => "示例数据 · 未执行"
        };
        shell.Summary.Text = $"{page.Views.Length} 个视图    工位 {Station}    12 × 8    {_viewZoom}%";
        if (errors.Length > 0)
        {
            var list = new Panel { Padding=new(12),Spacing=6 };
            list.Add(Section("绑定问题 · 选择一项定位到属性"));
            foreach (var issue in errors) list.Add(Row(issue.ToString(),() => Guard(() => LocateIssue(issue))));
            shell.Summary.Text = $"{errors.Length} 处绑定需要修复    草稿可以保存";
            area.Content = list;
        }
        else
        {
            var preview = new Grid();
            area.Content = preview;
            var canvas = DesignCanvas = new OutputCanvas(page, ports, Domains, order, StationIds, Station, editing:true);
            var occupied = new Grid
            {
                ColumnSpec = string.Join(",",Enumerable.Repeat("*",12)),
                RowSpec = string.Join(",",Enumerable.Repeat("*",8)),
                ColumnSpacing = 6, RowSpacing = 6
            };
            for (int i = 0; i < 96; i++)
            {
                var cell = new Border { BackgroundColor = Color.FromRgb(0xF3F7FB), CornerRadius = 1 };
                Grid.SetColumn(cell,i % 12);
                Grid.SetRow(cell,i / 12);
                occupied.Add(cell);
            }
            preview.Add(occupied);
            preview.Add(canvas);
            if (page.Views.Length == 0)
            {
                var welcome = new Panel { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center, Spacing = 10 };
                welcome.Add(new TextBlock { Text = "从公开输出开始", FontSize = 22, Foreground = Color.FromRgb(0x173550) },
                    new TextBlock { Text = "拖入字段或按回车添加默认视图，也可选择左侧的其他视图。", FontSize = 15 });
                if (ports.FirstOrDefault(p => p.Type is { Kind:OutputKind.Series, Limits:not null }) is { } source)
                    welcome.Add(Key("用 " + source.Title + " 创建总览和详情",() => Guard(() => AddStationViews(source))));
                preview.Add(welcome);
            }
            canvas.Show(_previewMode switch
            {
                1 => new(Guid.Empty,[]), 3 => _viewResult!,
                _ => ViewSamples.Build(ports.Where(p => page.Views.Any(v => v.Binding.Source.Instance == p.Instance &&
                    v.Binding.Source.Output == p.Output)),canvas.Page.Views.Select(v => v.Binding.Source.At(Station)).Distinct(),_previewMode == 2)
            },Station);
            foreach (var v in page.Views) Handle(canvas.View(v.Id),v);
            if (_templateMode) preview.Add(new GroupSelection(this,canvas));
            void SizePreview()
            {
                preview.Width = Math.Max(744,area.Bounds.Width - 18) * _viewZoom / 100;
                preview.Height = Math.Max(464,area.Bounds.Height - 18) * _viewZoom / 100;
            }
            SizePreview();
            area.Observe(Control.BoundsProperty,_ => SizePreview());
            _dispatcher.TryPost(() =>
            {
                if (Designer != shell) return;
                area.HorizontalOffset = _previewX;
                area.VerticalOffset = _previewY;
                if (_focusHandle && _viewId != "")
                {
                    var pane = canvas.View(_viewId);
                    area.BringIntoView(pane);
                    pane.Context?.TryFocus(pane.DesignHandle);
                }
                _focusHandle = false;
            });
        }
        OutputTools(tools,ports);
        if (_templateMode) TemplateProperties(props,ports);
        else ViewProperties(props,ports,current);
        Status = "拖入视图或点 ＋ 添加    拖动手柄移动，方向键微调，Shift + 方向键调整大小";
    }

    // A full workbench rebuild must occur after the selector's property notification batch.
    private void DeferDesign(Action edit)
    {
        var owner = Designer;
        _dispatcher.TryPost(() => { if (Designer == owner && owner != null) Guard(edit); });
    }

    private void SelectPage(int index)
    {
        _pageIndex = index;
        if (Views.Pages.ElementAtOrDefault(index)?.Views.FirstOrDefault()?.Binding is { } selected)
        {
            _designSource=selected.Source with { Station="" };
            _fieldPath=selected.Field;
        }
        _viewId = "";
        _marked.Clear();
        _templateMode = false;
        _previewX = _previewY = 0;
    }

    private void AddPage()
    {
        var layout = Views;
        var page = new ViewPage(FreeKey("page",layout.Pages.Select(p => p.Id)),"页面 " + (layout.Pages.Length+1),[]);
        SelectPage(layout.Pages.Length);
        Edit(Project.WithDisplay(layout with { Pages=[..layout.Pages,page] }));
    }

    private void AddStationViews(OutputPort source)
    {
        var stationLayout = ViewExamples.Stations(Project,source.Instance);
        if (Views.Pages.Length <= 1 && CurrentPage.Views.Length == 0 && Views.Templates.Length == 0)
        {
            SelectPage(0);
            Edit(Project.WithDisplay(stationLayout));
            return;
        }
        throw new InvalidDataException("总览示例仅适用于空白设计，可在产品模板中另建多工位示例");
    }

    private void LocateIssue(PageIssue issue)
    {
        SelectPage(Array.FindIndex(Views.Pages,p => p.Id == issue.Page));
        _viewId = issue.View;
        Refresh();
        Status = issue.ToString();
        Shell.Find<ScrollViewer>("Inspector").ScrollToTop();
    }

    private void SavePage(ViewPage page,string? selection = null)
    {
        var design = Views;
        if (selection != null) _viewId = selection;
        Edit(Project.WithDisplay(design with
        {
            Pages=design.Pages.Length == 0 ? [page] : design.Pages.Select(p => p.Id == page.Id ? page : p).ToArray()
        }));
    }

    private void ShowWidget(string id,bool focus = false)
    {
        _viewId = id;
        _focusHandle = focus;
        Refresh();
    }
}
