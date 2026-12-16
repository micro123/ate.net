using Ate.Controls;
using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private int _templateIndex;
    private void TemplateProperties(Panel panel,OutputPort[] ports)
    {
        var page = CurrentPage;
        panel.Spacing = 4;
        panel.Add(Section("拖框选取视图或在此勾选"));
        foreach (var v in page.Views)
        {
            var check = new CheckBox { Height=27,Text=v.Title + " · " + v.Id,IsChecked=_marked.Contains(v.Id) };
            check.Observe(ToggleButton.IsCheckedProperty,_ =>
            {
                if (check.IsChecked) _marked.Add(v.Id); else _marked.Remove(v.Id);
                if (DesignCanvas != null) DesignCanvas.View(v.Id).Highlighted = check.IsChecked;
            });
            panel.Add(check);
        }
        var name = Field(panel,"模板名称","组合 " + (Views.Templates.Length+1));
        panel.Add(Row("保存为工程模板",() => Guard(() =>
        {
            var templates = Views.Templates;
            string id = FreeKey("template",templates.Select(t => t.Key));
            var template = ViewTemplate.Extract(id,name.Text.Trim(),page,_marked,ports,out _);
            _templateIndex = templates.Length;
            Edit(Project.WithDisplay(Views with { Templates=[..templates,template] }));
        })));
        if (Views.Templates.Length == 0) return;
        _templateIndex = Math.Clamp(_templateIndex,0,Views.Templates.Length-1);
        var t = Views.Templates[_templateIndex];
        var labels = Views.Templates.Select(v => v.Name+" · "+v.Key).ToArray();
        var choice = Options(panel,"复用工程模板",labels,labels[_templateIndex]);
        choice.SelectionChanged += (_,_) => DeferDesign(() => { _templateIndex = choice.SelectedIndex; Refresh(); });
        var current = page.Views.SingleOrDefault(v => v.Id == _viewId)?.Origin;
        bool replacing = current?.Template == t.Key && current.Package == "";
        var sources = new Dictionary<string,Func<OutputAddress>>();
        var slots = new[] { "跟随当前工位" }.Concat(Project.Operation.Order.Select(s => "固定工位 "+s)).ToArray();
        string original = replacing ? page.Views.First(v => v.Origin?.Group == current!.Group).Binding.Source.Station : "";
        var station = Options(panel,"统一工位",slots,original == "" ? slots[0] : "固定工位 "+original);
        foreach (var input in t.Inputs)
        {
            var allowed = ports.Where(p => input.Accepts(p.Type)).ToArray();
            if (allowed.Length == 0)
            {
                panel.Add(Section($"缺少输入 {input.Key} · {input.Type.Identity} {input.Type.Unit}"));
                return;
            }
            var items = allowed.Select(p => p.Title + " · " + p.Instance + "/" + p.Output).ToArray();
            var prior = replacing ? page.Views.FirstOrDefault(v => v.Origin?.Group == current!.Group && v.Origin.Input == input.Key) : null;
            int index = Array.FindIndex(allowed,p => p.Instance == prior?.Binding.Source.Instance && p.Output == prior.Binding.Source.Output);
            var source = Options(panel,input.Key+"  "+input.Type.Unit,items,items[Math.Max(0,index)]);
            sources.Add(input.Key,() => allowed[source.SelectedIndex].Address(station.SelectedIndex == 0 ? "" :
                Project.Operation.Order[station.SelectedIndex-1].ToString()));
        }
        var location = ViewFields(panel,"插入列 / 行 · 留空自动排列","","");
        void Use(bool replace)
        {
            var members = page.Views.Where(v => v.Origin?.Group == current?.Group).ToArray();
            var basis = replace ? page with { Views=page.Views.Except(members).ToArray() } : page;
            int w = t.Views.Max(v => v.Bounds.X + v.Bounds.Width);
            int h = t.Views.Max(v => v.Bounds.Y + v.Bounds.Height);
            var space = location.Any(b => b.Text != "") ? new ViewBounds(int.Parse(location[0].Text)-1,int.Parse(location[1].Text)-1,w,h)
                : replace ? new(members.Min(v => v.Bounds.X),members.Min(v => v.Bounds.Y),w,h)
                : basis.Space(w,h) ?? throw new InvalidDataException("模板无法放入空白区域");
            string group = replace ? current!.Group : FreeKey("group",page.Views.Select(v => v.Origin?.Group ?? ""));
            var next = t.Insert(basis,group,space.X,space.Y,sources.ToDictionary(k => k.Key,k => k.Value()),
                ports,Project.Operation.Order);
            _templateMode = false;
            SavePage(next,next.Views.First(v => v.Origin?.Group == group).Id);
        }
        panel.Add(Key("插入模板",() => Guard(() => Use(false))));
        if (replacing) panel.Add(Row("替换所选组合的输入",() => Guard(() => Use(true))));
    }

    private sealed class GroupSelection(VisualDesk owner,OutputCanvas canvas) : Control
    {
        private Point? _start;
        private Rect _box;

        protected override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Button != PointerButton.Left || owner.Busy || !TryCapturePointer()) return;
            _start = e.LocalPosition;
            _box = new(e.LocalPosition.X,e.LocalPosition.Y,1,1);
            e.Handled = true;
        }

        protected override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (_start is not { } start) return;
            var p = e.LocalPosition;
            _box = new(Math.Min(start.X,p.X),Math.Min(start.Y,p.Y),Math.Max(1,Math.Abs(p.X-start.X)),Math.Max(1,Math.Abs(p.Y-start.Y)));
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (_start == null) return;
            _start = null;
            ReleasePointerCapture();
            owner._marked.Clear();
            foreach (var v in canvas.Page.Views)
            {
                var area = canvas.View(v.Id).WindowBounds;
                if (area.X < WindowBounds.X+_box.Right && area.Right > WindowBounds.X+_box.X &&
                    area.Y < WindowBounds.Y+_box.Bottom && area.Bottom > WindowBounds.Y+_box.Y) owner._marked.Add(v.Id);
            }
            e.Handled = true;
            owner.Guard(owner.Refresh);
        }

        protected override void OnPointerCaptureLost() { _start = null; InvalidateVisual(); }
        protected override void OnRender(RenderContext draw)
        {
            if (_start.HasValue) draw.StrokeRect(_box,2,Color.FromRgb(0x0966AF));
        }
    }
}
