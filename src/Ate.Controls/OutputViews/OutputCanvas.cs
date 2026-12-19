using System.Text;
using Ate.Outputs;
using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.RuntimeDsl;

namespace Ate.Controls;

public sealed partial class OutputCanvas : ContainerControl, IDisposable
{
    private readonly RuntimeView _page;
    private readonly Dictionary<string,OutputView> _views = [];
    private readonly Dictionary<string,OutputPort> _ports = [];
    private readonly Dictionary<string,OutputSnapshot?> _sources = [];
    private readonly Dictionary<string,string?> _selection = [];
    private readonly Dictionary<string,string> _filters = [];
    private readonly Dictionary<string,Guid> _pins = [];
    private readonly Dictionary<string,(string[] Keys,string? Prior)> _locating = [];
    private OutputFrame _frame = new(Guid.Empty,[]);
    private bool _disposed;
    public ViewPage Page { get; }
    public string Station { get; private set; } = "";
    public OutputView View(string id) => _views[id];
    public OutputSnapshot? Source(string id) => _sources.GetValueOrDefault(id);
    public event Action<string>? Activated;

    public OutputCanvas(ViewPage page, OutputPort[] ports, string order = "ABCD",
        string[]? stations = null, string? selected = null, bool editing = false, bool compact = false)
        : this(page, ports, DesktopDomains.Current, order, stations, selected, editing, compact) { }

    internal OutputCanvas(ViewPage page, OutputPort[] ports, DesktopDomains domains, string order = "ABCD",
        string[]? stations = null, string? selected = null, bool editing = false, bool compact = false,
        int layoutRows = DashboardLayout.Rows)
    {
        page.RequireValid(ports,order);
        if (stations != null && selected != null) page = ViewExamples.Overview(page, stations, selected, editing, compact);
        Page = page;
        // Only validated grid coordinates enter the DSL. All identifiers below are generated locally.
        var controls = new RuntimeControlRegistry();
        controls.Add("Grid", static () => new Grid { RowSpacing = 6, ColumnSpacing = 6 })
            .Property<string>(nameof(Grid.RowSpec), static (g,v) => g.RowSpec = v)
            .Property<string>(nameof(Grid.ColumnSpec), static (g,v) => g.ColumnSpec = v)
            .Content(static (g,c) => g.Add(c), multiple:true);
        controls.Add("OutputView",static () => new OutputView());
        var layout = new StringBuilder("Grid Layout { ColumnSpec: \"*,*,*,*,*,*,*,*,*,*,*,*\"; RowSpec: \"")
            .AppendJoin(',',Enumerable.Repeat("*",layoutRows)).AppendLine("\"");
        for (int i = 0; i < page.Views.Length; i++)
        {
            var r = page.Views[i].Bounds;
            layout.AppendLine(FormattableString.Invariant(
                $"OutputView Item{i} {{ Grid.Row: {r.Y}; Grid.Column: {r.X}; Grid.RowSpan: {r.Height}; Grid.ColumnSpan: {r.Width} }}"));
        }
        _page = RuntimeView.Load(layout.Append('}').ToString(),controls:controls);
        InsertChild(0,_page.Root);
        for (int i = 0; i < page.Views.Length; i++)
        {
            var view = page.Views[i];
            var a = view.Binding.Source;
            var pane = _views[view.Id] = _page.Find<OutputView>($"Item{i}");
            _ports[view.Id] = ports.Single(p => p.Instance == a.Instance && p.Output == a.Output);
            // A linked table is an input to other widgets. Keep its native row-selection behavior.
            if (!page.Views.Any(v => v.Binding.Rows?.Any(r => r.SelectedBy == view.Id) == true))
                pane.BindDomain(domains,_ports[view.Id],view);
            pane.FilterChanged += query => _filters[view.Id] = query;
            pane.RowChanged += key => Select(view.Id,key);
            pane.CursorChanged += index => Move(view.Id,index);
            pane.ChannelOpened += cell => Drill(view,cell);
            pane.ChannelClosed += () => { _drill.Remove(view.Id); Prune(); };
            pane.PointerDown += (_,e) => { if (e.Button == PointerButton.Left) Activated?.Invoke(view.Id); };
        }
        AttachmentChanged += window =>
        {
            if (window == null) CancelReads();
            else if (!_disposed && _frame.Snapshots.Count > 0) Refresh(true);
        };
        Show(_frame,selected ?? order[..1]);
    }

    protected override Size OnMeasure(Size available) => _page.Root.Measure(available);
    protected override void OnArrange(Size finalSize) => _page.Root.Arrange(Rect.FromSize(finalSize));

    public void Show(OutputFrame frame, string station)
    {
        ObjectDisposedException.ThrowIf(_disposed,this);
        bool changed = station != Station || frame.Batch != _frame.Batch || frame.Historical != _frame.Historical;
        if (changed)
        {
            CancelReads();
            _pins.Clear();
            _sources.Clear();
            _selection.Clear();
            _filters.Clear();
            _locating.Clear();
        }
        else if (frame != _frame) _locating.Clear();
        _frame = frame;
        Station = station;
        Refresh(changed);
    }

    public void Pin(string instance, Guid? invocation)
    {
        if (invocation == null) _pins.Remove(instance);
        else _pins[instance] = invocation.Value;
        Refresh(true);
    }

    public void Locate(string id, string[]? keys)
    {
        if (keys == null)
        {
            if (!_locating.Remove(id,out var previous)) return;
            _selection[id] = previous.Prior;
        }
        else
        {
            _locating[id] = (keys,_selection.GetValueOrDefault(id));
            _selection[id] = null;
        }
        Refresh(true);
    }

    private void Refresh(bool force)
    {
        HashSet<string> changed = [];
        foreach (var view in Page.Views.OrderBy(v => v.Binding.Rows?.Length ?? 0))
        {
            var a = view.Binding.Source;
            var snap = _frame.Find(a,Station,a.At(Station) == Station && _pins.TryGetValue(a.Instance,out var pin) ? pin : null);
            var old = Source(view.Id);
            bool replaced = snap?.Identity != old?.Identity;
            if (replaced)
            {
                _selection.Remove(view.Id);
                _locating.Remove(view.Id);
                _filters.Remove(view.Id);
            }
            if (snap != null && replaced)
                view.Binding.Check(new(a.Instance,a.Output,view.Title,snap.Root.Type));
            _sources[view.Id] = snap;
            if (!force && !replaced && !Follows(view,changed) &&
                (snap == null || _rendered.GetValueOrDefault(view.Id) == Origin(view,snap))) continue;
            Render(view);
            changed.Add(view.Id);
        }
        Prune();
    }

    private static bool Follows(PageView v, HashSet<string> ids) =>
        v.Binding.Rows?.Any(p => ids.Contains(p.SelectedBy)) == true;

    private void Select(string id, string? key)
    {
        if (_selection.GetValueOrDefault(id) == key) return;
        _selection[id] = key;
        HashSet<string> changed = [id];
        foreach (var v in Page.Views.OrderBy(v => v.Binding.Rows?.Length ?? 0))
        {
            if (!Follows(v,changed)) continue;
            _selection.Remove(v.Id);
            _locating.Remove(v.Id);
            Render(v);
            changed.Add(v.Id);
        }
        Prune();
    }

    private readonly Dictionary<string,string> _rendered = [];
    private string Origin(PageView view, OutputSnapshot snap)
    {
        var id = snap.Identity;
        var a = view.Binding.Source;
        var calls = _frame.Calls(a,Station);
        string quality = snap.Quality switch
        {
            OutputQuality.Frozen => "冻结  ", OutputQuality.Expired => "已过期  ", OutputQuality.Unavailable => "无数据  ", _ => ""
        };
        string source = _frame.Previous(id) ? "上次完成  " : _frame.Historical ? "回放  " : "";
        var row = string.Join(" / ",(view.Binding.Rows ?? []).Select(r => r.Fixed != "" ?
            "固定 " + r.Fixed : _selection.GetValueOrDefault(r.SelectedBy)).Where(s => !string.IsNullOrEmpty(s)));
        string call = calls.Count <= 1 && source == "" ? "" : "  调用 " + id.Invocation.ToString("N")[..8];
        return (quality + source + row + (a.Station == "" ? "  " + id.Station : "") + call).Trim();
    }

    private void Render(PageView v)
    {
        string id = v.Id;
        var b = v.Binding;
        var snap = Source(id);
        _drill.Remove(id);
        _bound.Remove(id);
        var root = snap?.Root ?? new OutputCell(_ports[id].Type.PublicType(),null,"等待数据");
        var cell = b.Resolve(root,k => _selection.GetValueOrDefault(k));
        string origin = _rendered[id] = snap == null ? "工位 " + b.Source.At(Station) : Origin(v,snap);
        string title = b.Source.Station == "" ? v.Title : b.Source.Station + "  ·  " + v.Title;
        var data = new ViewContent(title,cell,v.View,b.Columns?.Select(c => c.Key).ToArray(),v.Precision,origin,
            Selected:_selection.GetValueOrDefault(id),Filter:_filters.GetValueOrDefault(id) ?? "",
            OnlyKeys:_locating.GetValueOrDefault(id).Keys);
        if (cell.Type.Trace && cell.HasValue && snap != null)
        {
            var key = new ReadKey(snap.Identity,cell.Value!.Text!);
            _bound[id] = (key,data);
            if (Read(snap,key) is { Done:true } request) { Present(v,request,data); return; }
        }
        View(id).Show(data);
        if (v.View == "table") _selection[id] = View(id).Selected;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelReads();
        foreach (var pane in _views.Values) pane.ReleaseDomain();
        _page.Dispose();
    }
}
