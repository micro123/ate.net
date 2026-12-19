using Ate.Controls;
using Ate.Outputs;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;
using SimpleSharp.Gui.Text;

namespace Ate.Harmonics.Viewer;

// Depends on the public result, never on the harmonics runtime or the instrument driver.
public sealed class HarmonicViewer : IDomainViewer
{
    public DomainView? Create(string node, string output, string field, OutputType type, string[]? columns)
    {
        if (node != "analysis" || output != "spectrum" || field != "" ||
            type.Identity != "ate.harmonics.spectrum@1" || type.Kind != OutputKind.Table ||
            columns != null && (!columns.Contains("rms") || !columns.Contains("frequency"))) return null;
        var chart = new SpectrumChart();
        return new("谐波柱图", chart, chart.Show);
    }

    private sealed class SpectrumChart : Control
    {
        private const float Left = 58;
        private (double Frequency, double Rms)[] _bins = [];
        private int _cursor;
        private float Slot => (Bounds.Width - Left - 6) / Math.Max(1,_bins.Length);

        public SpectrumChart()
        {
            Focusable = true;
            AccessibleName = "谐波柱图";
            ToolTipText = "悬停或使用左右方向键查看各阶有效值";
            PointerMove += (_,e) => Select((int)Math.Floor((e.LocalPosition.X-Left)/Math.Max(1,Slot)));
            PointerDown += (_,e) =>
            {
                Context?.FocusFromInput(this);
                Select((int)Math.Floor((e.LocalPosition.X-Left)/Math.Max(1,Slot)));
            };
            KeyDown += (_,e) =>
            {
                if (!e.IsDown || e.Key != (int)Key.Left && e.Key != (int)Key.Right) return;
                Select(_cursor + (e.Key == (int)Key.Left ? -1 : 1));
                e.Handled = true;
            };
        }

        internal void Show(ViewContent data)
        {
            _bins = data.Cell.Value!.Items.Select(row =>
                (row.Fields["frequency"].Number, row.Fields["rms"].Number)).ToArray();
            if (_bins.Length is < 2 or > 32 || _bins.Any(b => b.Rms < 0))
                throw new InvalidDataException("谐波分量数据无效");
            Select(_cursor, refresh:true);
        }

        private void Select(int index, bool refresh = false)
        {
            if (_bins.Length == 0) return;
            index = Math.Clamp(index,0,_bins.Length-1);
            if (!refresh && index == _cursor) return;
            _cursor = index;
            var item = _bins[_cursor];
            AccessibleName = $"谐波柱图  H{_cursor+1}   {item.Frequency:G6} Hz   {item.Rms:G6} V";
            InvalidateVisual();
        }

        protected override bool OnHitTest(Point localPoint) => true;

        protected override void OnRender(RenderContext draw)
        {
            if (_bins.Length == 0 || Bounds.Width < 96 || Bounds.Height < 36 || Theme?.FontAtScale(1) is not { } face)
                return;
            var font = face.AtScale(Scale * 13 / face.PixelSize);
            var ink = Color.FromRgb(0x1C4561);
            var tick = Color.FromRgb(0x516A80);
            void Label(string text, float x, float y, float width, float align, Color color)
            {
                var layout = TextLayout.Create(font,text,float.PositiveInfinity,scale:Scale);
                if (layout.Width > width) return;
                draw.DrawText(layout,new(x+(width-layout.Width)*align,y-layout.Height/2),color);
            }
            var bin = _bins[_cursor];
            string readout = Bounds.Width >= 350
                ? $"有效值    H{_cursor+1}     {bin.Frequency:G5} Hz     {bin.Rms:G6} V"
                : $"H{_cursor+1}   {bin.Rms:G4} V";
            Label(readout,0,10,Bounds.Width,0,ink);
            if (Bounds.Height < 78) return;

            const float top = 31;
            float baseline = Bounds.Height-21, height = baseline-top;
            double max = _bins.Max(b => b.Rms);
            if (max == 0) max = 1;
            int grid = height < 90 ? 2 : 4;
            for (int line=0; line<=grid; line++)
            {
                float y = baseline-height*line/grid;
                draw.FillRect(new(Left,y,Slot*_bins.Length,1),Color.FromRgb(0xD9E4EC));
                Label((max*(line/(double)grid)).ToString("G3"),0,y,Left-8,1,tick);
            }
            float width = Math.Min(42,Slot*.53f);
            int skip = Math.Max(1,(int)Math.Ceiling(34/Slot));
            for (int i=0; i<_bins.Length; i++)
            {
                float x = Left+i*Slot, h = (float)(_bins[i].Rms/max)*height;
                if (i==_cursor)
                {
                    draw.FillRect(new(x+Slot/2,top-4,1,height+4),Color.FromRgb(0x94B6CF));
                    draw.FillRoundedRect(new(x+(Slot-width)/2,baseline+2,width,2),1,Color.FromRgb(0x0568AF));
                }
                if (h>0) draw.FillRect(new(x+(Slot-width)/2,baseline-h,width,h),
                    i==_cursor ? Color.FromRgb(0x0568AF) : Color.FromRgb(0x14857E));
                if (i%skip==0) Label("H"+(i+1),x+Slot/2-17,baseline+11,34,.5f,i==_cursor ? ink : tick);
            }
        }
    }
}
