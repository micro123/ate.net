using Ate.Visual;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Dsl;
using SimpleSharp.Gui.Rendering;

namespace Ate;

public sealed partial class VisualDesk
{
    private void UpdateMarkers()
    {
        if (Shell.Find<ScrollViewer>("Board").Content is not TreeDataGrid<string> tree) return;
        for (int i = tree.FirstRealizedIndex; i < tree.FirstRealizedIndex + tree.RealizedCount; ++i)
            if (tree.GetRealizedItem(i) is ContainerControl item && item.Children[0] is StepRow row)
                row.RefreshMarker();
    }

    private sealed class StepName : Grid
    {
        internal readonly TextBlock Title = new() { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center };
        internal readonly PointButton Point = new();
        private bool _current;

        internal StepName()
        {
            ColumnSpec = "24,18,*";
            SetColumn(Title, 2);
            Add(Point,Title);
        }

        internal void Show(bool current, VisualBreakpoint? point, bool editable)
        {
            Point.IsEnabled = editable;
            Point.AccessibleName = point == null ? "设置断点" : "移除断点    " + Describe(point);
            Point.ToolTipText = point == null ? "设置断点  F9" : Describe(point) + "    移除 F9    编辑 Ctrl+F9";
            Point.Stop = point;
            Point.InvalidateVisual();
            if (_current == current) return;
            _current = current;
            InvalidateVisual();
        }

        protected override void OnRender(RenderContext draw)
        {
            if (!_current) return;
            var color = Color.FromRgb(0x995000);
            float y = Bounds.Height / 2;
            draw.FillRect(new(24,y-3,8,6),color);
            draw.FillTriangle(new(31,y-7),new(39,y),new(31,y+7),color);
        }
    }

    private sealed class PointButton : Button
    {
        internal VisualBreakpoint? Stop;

        protected override void OnRender(RenderContext draw)
        {
            float x = Bounds.Width / 2, y = Bounds.Height / 2;
            if (IsHovered || IsPressed) draw.FillRoundedRect(new(x-11,y-11,22,22),4,Color.FromRgb(0xF9DDE1));
            var red = Color.FromRgb(0xBD2844);
            if (Stop == null)
                draw.StrokeRoundedRect(new(x-4,y-4,8,8),4,1,IsHovered ? red : Color.FromRgb(0x829AB0));
            else if (Stop.Comparison == 0) draw.FillRoundedRect(new(x-6,y-6,12,12),6,red);
            else
            {
                draw.FillTriangle(new(x-7,y),new(x,y-7),new(x+7,y),red);
                draw.FillTriangle(new(x-7,y),new(x+7,y),new(x,y+7),red);
                draw.FillRect(new(x-1.5f,y-1.5f,3,3),Color.White);
            }
        }
    }
}
