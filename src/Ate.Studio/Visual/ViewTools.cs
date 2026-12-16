using Ate.Components;
using Ate.Controls;
using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using InputKey = SimpleSharp.Gui.Key;

namespace Ate;

public sealed partial class VisualDesk
{
    private sealed record Pick(string Path,string Title,OutputType Type,string Parent);

    private sealed class OutputFieldLabel(Action<Pick,Point> drop) : TextBlock
    {
        internal Pick Field = null!;
        private Pick? _drag;

        // Allow the TreeView to keep its selection, expansion, touch and keyboard behavior.
        protected override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Button==PointerButton.Left && !e.IsTouch && TryCapturePointer()) _drag=Field;
        }

        protected override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (_drag is not { } field || e.Button!=PointerButton.Left) return;
            _drag=null;
            ReleasePointerCapture();
            drop(field,e.WindowPosition);
        }

        protected override void OnPointerCaptureLost() => _drag=null;
    }

    private static Pick[] Picks(OutputPort port)
    {
        var all = new List<Pick>();
        void Add(string path,string name,OutputType type,string parent)
        {
            all.Add(new(path,name,type,parent));
            foreach (var field in type.SelectableFields())
                Add(path == "" ? field.Key : path+"."+field.Key,field.Title,field.Type,path);
        }
        Add("",port.Title,port.Type,"/");
        return all.ToArray();
    }

    private void OutputTools(Panel tools,OutputPort[] ports)
    {
        var sources = ports.OrderBy(p => p.Instance == OutputCatalog.Run ? 4 :
            p.Type.Kind == OutputKind.Record ? 0 : p.Type.Limits != null && p.Type.Trace ? 1 : p.Type.Trace ? 2 : 3).ToArray();
        var port = sources.FirstOrDefault(p => p.Address() == _designSource) ?? sources[0];
        _designSource = port.Address();
        var captions = sources.Select(p => p.Title + (p.Type.Unit == "" ? "" : " / " + p.Type.Unit) +
            (sources.Count(s => s.Title == p.Title) > 1 ? " · "+p.Instance : "")).ToArray();
        var source = Options(tools,"公开输出",captions,captions[Array.IndexOf(sources,port)]);
        source.AccessibleName = "公开输出";
        source.ToolTipText = port.Instance + " / " + port.Output;
        source.SelectionChanged += (_,_) => DeferDesign(() =>
        {
            _designSource = sources[source.SelectedIndex].Address();
            _fieldPath = "";
            Refresh();
            Shell.Find<ScrollViewer>("Tools").ScrollToTop();
        });
        var picks = Picks(port);
        var selected = picks.FirstOrDefault(f => f.Path == _fieldPath) ?? picks[0];
        _fieldPath = selected.Path;
        var choices = new Border();
        var block = Project.Blocks.FirstOrDefault(b => b.Id == port.Instance);
        var companion = block?.Component is { } call &&
            Project.ResolveComponent(call) is { UseViewByDefault:true, View:{ } template } &&
            template.Inputs[0].Key == port.Output ? template : null;
        void AddDefault(Pick pick,Point? point=null)
        {
            if (pick.Path == "" && companion != null) InsertCompanion(block!,point);
            else AddWidget(port,pick,ViewCatalog.Match(pick.Type),point);
        }
        void Choice(Pick pick)
        {
            selected = pick;
            _fieldPath = pick.Path;
            var palette = new Panel { Spacing = 3 };
            string unit = pick.Type.Unit == "" ? "" : " · " + pick.Type.Unit;
            palette.Add(Section(pick.Title + unit));
            void Offer(string title,bool primary,string help,Action<Point?> place)
            {
                var add = Row("＋  " + title,() => Guard(() => place(null)),primary);
                add.AccessibleName = "添加" + title;
                add.ToolTipText = "拖入或点击添加    " + help;
                add.PointerUp += (_,e) =>
                {
                    if (add.IsPressed && DesignCanvas?.WindowBounds.Contains(e.WindowPosition) == true)
                        Guard(() => place(e.WindowPosition));
                };
                palette.Add(add);
            }
            bool grouped = pick.Path == "" && companion != null;
            if (grouped)
                Offer("默认组合",true,$"{companion!.Name} · {companion.Views.Length} 个视图",p => AddDefault(pick,p));
            foreach (var option in ViewCatalog.Choices(pick.Type))
                Offer(option.Name,!grouped && option == ViewCatalog.Match(pick.Type),
                    $"至少 {option.Width} × {option.Height} 格",p => AddWidget(port,pick,option,p));
            choices.Child = palette;
        }
        if (picks.Length > 1 || companion != null)
        {
            var tree = new TreeView<string> { ItemHeight = 27, Height = Math.Clamp(picks.Length*27+6,96,202),AccessibleName="输出字段" };
            void Display(Control c,Pick p)
            {
                var label = (OutputFieldLabel)c;
                label.Field=p;
                label.Text = p.Path == "" ? "整个结果" : p.Title + (p.Type.Unit == "" ? "" : "  " + p.Type.Unit);
                label.ToolTipText = $"{p.Path}    {p.Type.Identity}    拖到画布或按回车添加默认视图";
            }
            var children = picks.ToLookup(p => p.Parent);
            _treeBinding = tree.Connect([picks[0]],p => "."+p.Path,p => children[p.Path],p =>
            {
                var text = new OutputFieldLabel((field,point) =>
                {
                    if (tree.Context != null && DesignCanvas?.WindowBounds.Contains(point)==true)
                        Guard(() => AddDefault(field,point));
                }) { FontSize = 14, Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
                Display(text,p);
                return text;
            },Display);
            foreach (var p in picks.Where(p => children.Contains(p.Path) &&
                (p.Path == "" || p.Path == selected.Path || selected.Path.StartsWith(p.Path+"."))))
                tree.SetExpanded("."+p.Path,true);
            tree.SelectedKey = "."+selected.Path;
            tree.SelectionChanged += (_,_) =>
            {
                if (picks.FirstOrDefault(p => "."+p.Path == tree.SelectedKey) is { } pick) Choice(pick);
            };
            tree.ItemActivated += (_,_) => Guard(() => AddDefault(selected));
            tools.Add(tree);
        }
        Choice(selected);
        tools.Add(choices);
        if (port.Type.Kind == OutputKind.Record && selected.Path.Length > 0)
            tools.Add(Row("＋  整个结果",() => Guard(() => AddDefault(picks[0]))));
        if (CurrentPage.Views.Length == 0 && ports.Any(p => p.Type is { Kind:OutputKind.Series,Limits:not null }))
            tools.Add(Section("快速开始"),Row("四工位总览和详情",() => Guard(() =>
                AddStationViews(ports.First(p => p.Type is { Kind:OutputKind.Series,Limits:not null })))));
        tools.Add(Section("页面"),Row("放大画布",() => { _viewZoom = Math.Min(175,_viewZoom+25); Refresh(); }),
            Row("缩小画布",() => { _viewZoom = Math.Max(75,_viewZoom-25); Refresh(); }));
    }

    private ViewBounds Place(int w,int h,Point? point)
    {
        if (point is not { } pos || DesignCanvas is not { } canvas)
            return CurrentPage.Space(w,h) ?? throw new InvalidDataException("当前页面空白区域不足，请调整布局或新建页面");
        var area = canvas.WindowBounds;
        return new(Math.Clamp((int)((pos.X-area.X)*12/area.Width)-w/2,0,12-w),
            Math.Clamp((int)((pos.Y-area.Y)*8/area.Height)-h/2,0,8-h),w,h);
    }

    private static IEnumerable<(string Path,OutputType Table)> Tables(OutputPort port,string field)
    {
        OutputType type = port.Type;
        string path = "";
        foreach (var part in field == "" ? Array.Empty<string>() : field.Split('.'))
        {
            if (type.Kind == OutputKind.Table) yield return (path,type);
            type = type.Field(part).Type;
            path = path == "" ? part : path+"."+part;
        }
    }

    private ViewSelection BindField(OutputPort port,Pick pick,string station)
    {
        var rows = new List<RowSelection>();
        foreach (var (path,type) in Tables(port,pick.Path))
        {
            var link = CurrentPage.Views.FirstOrDefault(v => v.Binding.Source == port.Address(station) &&
                v.View == "table" && v.Binding.Field == path && (v.Binding.Rows ?? []).SequenceEqual(rows));
            if (link == null)
                throw new InvalidDataException($"请先添加“{Picks(port).Single(p => p.Path == path).Title}”表，再选择跟随行或固定工况");
            rows.Add(new(path,link.Id));
        }
        return ViewSelection.For(port,pick.Path,station,rows.Count == 0 ? null : rows.ToArray(),
            pick.Type.Kind == OutputKind.Table ? pick.Type.VisibleFields.Select(f => f.Key).ToArray() : null);
    }

    private void AddWidget(OutputPort port,Pick pick,ViewDescriptor option,Point? point = null)
    {
        var page = CurrentPage;
        var bounds = Place(option.Width,option.Height,point);
        var binding = BindField(port,pick,"");
        var widget = new PageView(FreeKey("view",page.Views.Select(v => v.Id)),pick.Title,binding,option.Key,option.Version,bounds);
        var next = page with { Views=[..page.Views,widget] };
        next.RequireValid(OutputCatalog.For(Project),Project.Operation.Order);
        _templateMode = false;
        _focusHandle = true;
        SavePage(next,widget.Id);
    }

    private void ChangeView(PageView widget)
    {
        var page = CurrentPage;
        var next = page with { Views=page.Views.Select(v => v.Id == widget.Id ? widget : v).ToArray() };
        var ports = OutputCatalog.For(Project);
        var prior = page.Check(ports,Project.Operation.Order);
        var issue = next.Check(ports,Project.Operation.Order).FirstOrDefault(e => e.View == widget.Id || !prior.Contains(e));
        if (issue != null) throw new InvalidDataException(issue.ToString());
        SavePage(next,widget.Id);
    }

    private void Handle(OutputView control,PageView item)
    {
        control.Designing = !_templateMode;
        control.Highlighted = _templateMode ? _marked.Contains(item.Id) : item.Id == _viewId;
        var grip = control.DesignHandle;
        grip.Click += (_,_) => Guard(() => ShowWidget(item.Id,true));
        grip.PointerUp += (_,e) =>
        {
            if (!grip.IsPressed || DesignCanvas?.WindowBounds.Contains(e.WindowPosition) != true ||
                grip.WindowBounds.Contains(e.WindowPosition)) return;
            Guard(() => ChangeView(item with { Bounds = Place(item.Bounds.Width,item.Bounds.Height,e.WindowPosition) }));
        };
        grip.KeyDown += (_,e) =>
        {
            if (!e.IsDown) return;
            var (x,y) = (InputKey)e.Key switch
            {
                InputKey.Left => (-1,0), InputKey.Right => (1,0), InputKey.Up => (0,-1), InputKey.Down => (0,1), _ => (0,0)
            };
            if ((x,y) == (0,0)) return;
            e.Handled = true;
            Guard(() =>
            {
                var r = item.Bounds;
                _focusHandle = true;
                ChangeView(item with { Bounds = e.Modifiers == (uint)KeyModifiers.Shift ?
                    r with { Width=r.Width+x,Height=r.Height+y } : r with { X=r.X+x,Y=r.Y+y } });
            });
        };
    }
}
