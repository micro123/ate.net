using SimpleSharp.Gui;
using SimpleSharp.Gui.Charts;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate;

// The overview stays at a fixed scale as the editor pans or zooms.
internal sealed class GraphOverview : Control
{
    private readonly NodeGraph _graph;
    private readonly IReadOnlyList<NodeGraphNode> _nodes;
    private readonly Rect _extent;
    private const float WidthOfCard = 146, HeightOfCard = 48;

    internal GraphOverview(NodeGraph graph)
    {
        _graph = graph;
        _nodes = graph.Data!.Nodes;
        float left = _nodes.Min(n => n.Position.X), top = _nodes.Min(n => n.Position.Y);
        _extent = new(left, top, _nodes.Max(n => n.Position.X) - left + WidthOfCard,
            _nodes.Max(n => n.Position.Y) - top + HeightOfCard);
        ToolTipText = "点击缩略图定位，按 Home 适应窗口";
        graph.Observe(NodeGraph.SelectedNodeIdsProperty, _ => InvalidateVisual());
        graph.Observe(BoundsProperty, _ => InvalidateVisual());
        graph.PointerMove += (_, _) => InvalidateVisual();
        graph.PointerWheel += (_, _) => InvalidateVisual();
        graph.KeyDown += (_, _) => InvalidateVisual();
    }

    private (Point Origin, float Scale) Transform()
    {
        float scale = Math.Min((Bounds.Width - 16) / _extent.Width, (Bounds.Height - 16) / _extent.Height);
        return (new((Bounds.Width - _extent.Width * scale) / 2 - _extent.X * scale,
                    (Bounds.Height - _extent.Height * scale) / 2 - _extent.Y * scale), scale);
    }

    protected override void OnRender(RenderContext draw)
    {
        var (origin, scale) = Transform();
        if (scale <= 0) return;
        var bounds = Rect.FromSize(Bounds.Size);
        using var clip = draw.Clip(bounds);
        draw.FillRect(bounds, Color.FromRgb(0xEAF0F6));
        foreach (var n in _nodes)
        {
            var rect = new Rect(origin.X + n.Position.X * scale, origin.Y + n.Position.Y * scale,
                Math.Max(2, WidthOfCard * scale), Math.Max(2, HeightOfCard * scale));
            draw.FillRect(rect, n.AccentColor ?? Color.FromRgb(0x176BBC));
            if (_graph.SelectedNodeIds.Contains(n.Id)) draw.StrokeRect(rect.Inflate(2), 2, Color.FromRgb(0xB9530A));
        }
        if (_graph.CaptureViewState().RootCamera is not { } camera) return;
        float w = _graph.Bounds.Width * scale / camera.Zoom, h = _graph.Bounds.Height * scale / camera.Zoom;
        var view = new Rect(origin.X + camera.Center.X * scale - w / 2, origin.Y + camera.Center.Y * scale - h / 2, w, h);
        var visible = view.Intersect(bounds);
        if (!visible.IsEmpty) draw.StrokeRect(visible, 1, Color.FromRgb(0x075FAB));
    }

    protected override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Button != PointerButton.Left) return;
        var (origin, scale) = Transform();
        var state = _graph.CaptureViewState();
        if (scale <= 0 || state.RootCamera is not { } camera) return;
        var center = new Point((e.LocalPosition.X - origin.X) / scale, (e.LocalPosition.Y - origin.Y) / scale);
        _graph.TryRestoreViewState(state with { RootCamera = camera with { Center = center } });
        InvalidateVisual();
        e.Handled = true;
    }
}
