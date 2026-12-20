using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Properties;
using SimpleSharp.Gui.Rendering;

namespace Ate;

// A preview of the current operator plan. The same sequence can contain
// zero to four named preparation checks between scanning and launch.
public sealed class OperationStrip : Grid
{
    public static readonly StyledProperty<string[]> StagesProperty =
        GuiProperty.Register<OperationStrip,string[]>(nameof(Stages),new(Array.Empty<string>()));
    public string[] Stages { get => GetValue(StagesProperty); set => SetValue(StagesProperty,value); }
    private readonly Border _row = new();

    public OperationStrip()
    {
        Add(_row);
        Observe(StagesProperty,e=>Show(e.NewValue));
    }

    private void Show(string[] stages)
    {
        if (stages.Length==0) { _row.Child=StudioUi.Text("请核对操作台设置",13,StudioUi.Danger); return; }
        var strip=new Grid {ColumnSpec=string.Join(",",Enumerable.Repeat("*",stages.Length))};
        for (int i=0;i<stages.Length;i++)
        {
            var stage=new Stage(i>0,i<stages.Length-1,i==stages.Length-2) {RowSpec="26,*",
                AccessibleName=$"{i+1}  {stages[i]}",ToolTipText=stages[i]};
            var ordinal=StudioUi.Text((i+1).ToString(),13,StudioUi.Paper,false);
            ordinal.HorizontalAlignment=Alignment.Center;
            var label=StudioUi.Text(stages[i],13,StudioUi.Ink,false);
            label.Margin=new(3,0);
            label.ScrollOnOverflow=true;
            label.HorizontalAlignment=Alignment.Center;
            SetRow(label,1);
            stage.Add(ordinal,label);
            SetColumn(stage,i);
            strip.Add(stage);
        }
        _row.Child=strip;
    }

    private sealed class Stage(bool left,bool right,bool launch) : Grid
    {
        protected override void OnRender(RenderContext draw)
        {
            float x=Bounds.Width/2;
            if (left) draw.FillRect(new(0,12,x,2),StudioUi.Edge);
            if (right) draw.FillRect(new(x,12,x,2),StudioUi.Edge);
            draw.FillRoundedRect(new(x-12,1,24,24),12,launch?StudioUi.Good:StudioUi.Accent);
        }
    }
}
